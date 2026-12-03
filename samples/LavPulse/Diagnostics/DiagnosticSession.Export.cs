using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Laveyana.LavPulse.Diagnostics;

internal sealed record DiagnosticSelection(DiagnosticCategory Categories, DateTimeOffset? Since = null,
    DateTimeOffset? Until = null, Guid? Session = null, Guid? Operation = null, string? Track = null, bool IncludeTrackIds = false);

internal sealed record DiagnosticSummary(long StoredBytes, int Events, long SelectedBytes, DiagnosticEvent[] Recent);

internal sealed partial class DiagnosticSession
{
    public async Task<DiagnosticSummary> InspectAsync(DiagnosticSelection selection, CancellationToken token)
    {
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var files = LogFiles();
            long bytes = 0;
            int events = 0;
            var recent = new PriorityQueue<DiagnosticEvent, DateTimeOffset>();
            foreach (var file in files)
            {
                if (!SelectedFile(file, selection.Categories)) continue;
                await foreach (var (line, entry) in ReadAsync(file, selection, token).ConfigureAwait(false))
                {
                    bytes += Encoding.UTF8.GetByteCount(line) + 1;
                    events++;
                    recent.Enqueue(entry, entry.Utc);
                    if (recent.Count > 30) recent.Dequeue();
                }
            }
            return new(files.Sum(file => file.Length), events, bytes,
                recent.UnorderedItems.Select(item => item.Element).OrderByDescending(item => item.Utc).ToArray());
        }
        finally { _storage.Release(); }
    }

    public async Task ExportAsync(string path, DiagnosticSelection selection, CancellationToken token)
    {
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32 * 1024, FileOptions.Asynchronous);
            using var archive = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
            var files = LogFiles();
            await using (var info = new StreamWriter(archive.CreateEntry("manifest.txt").Open(), new UTF8Encoding(false)))
            {
                await info.WriteLineAsync("LavPulse diagnostic events v1").ConfigureAwait(false);
                await info.WriteLineAsync($"Exported UTC {DateTimeOffset.UtcNow:O}").ConfigureAwait(false);
                await info.WriteLineAsync($"Categories {selection.Categories}").ConfigureAwait(false);
                await info.WriteLineAsync($"Current session discarded events {DroppedRecords}").ConfigureAwait(false);
            }
            foreach (var category in Categories)
            {
                token.ThrowIfCancellationRequested();
                if ((selection.Categories & category) == 0) continue;
                await using var writer = new StreamWriter(archive.CreateEntry($"{category}.jsonl", CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                foreach (var file in files.Reverse())
                {
                    if (!SelectedFile(file, category)) continue;
                    await foreach (var (line, entry) in ReadAsync(file, selection, token).ConfigureAwait(false))
                    {
                        string exported = selection.IncludeTrackIds || entry.Track is null ? line :
                            JsonSerializer.Serialize(entry with { Track = null }, DiagnosticJson.Default.DiagnosticEvent);
                        await writer.WriteLineAsync(exported.AsMemory(), token).ConfigureAwait(false);
                    }
                }
            }
        }
        finally { _storage.Release(); }
    }

    public async Task ObservePreviousSessionAsync(CancellationToken token)
    {
        if (!IsEnabled(DiagnosticCategory.System)) return;
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Guid? previous = null;
            bool sawStart = false, sawEnd = false;
            var selection = new DiagnosticSelection(DiagnosticCategory.System);
            foreach (var file in LogFiles())
            {
                if (!SelectedFile(file, DiagnosticCategory.System) || file.Name.StartsWith(_filePrefix, StringComparison.Ordinal)) continue;
                if (previous is { } id && !file.Name.Contains(id.ToString("N"), StringComparison.Ordinal)) break;
                await foreach (var (_, entry) in ReadAsync(file, selection, token).ConfigureAwait(false))
                {
                    previous ??= entry.Session;
                    sawStart |= entry.Event == "session.start";
                    sawEnd |= entry.Event == "session.end";
                }
                if (sawEnd) break;
            }
            if (previous.HasValue && sawStart && !sawEnd)
                Record(DiagnosticCategory.System, "session.incomplete", detail: previous.Value.ToString("N"));
        }
        finally { _storage.Release(); }
    }

    private static bool SelectedFile(FileInfo file, DiagnosticCategory categories) =>
        Categories.Any(category => (categories & category) != 0 && file.Name.EndsWith($"_{category}.jsonl", StringComparison.Ordinal));

    private static async IAsyncEnumerable<(string Line, DiagnosticEvent Event)> ReadAsync(FileInfo file,
        DiagnosticSelection selection, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        using var reader = file.OpenText();
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            DiagnosticEvent entry;
            try { entry = JsonSerializer.Deserialize(line, DiagnosticJson.Default.DiagnosticEvent); }
            catch (JsonException) { continue; }
            if (entry.Session == Guid.Empty || selection.Since is { } since && entry.Utc < since ||
                selection.Until is { } until && entry.Utc > until || selection.Session is { } session && entry.Session != session ||
                selection.Operation is { } operation && entry.Operation != operation || selection.Track is { } track && entry.Track != track)
                continue;
            yield return (line, entry);
        }
    }
}
