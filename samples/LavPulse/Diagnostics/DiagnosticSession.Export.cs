using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Laveyana.LavPulse.Diagnostics;

internal sealed record DiagnosticSelection(DiagnosticCategory Categories, DateTimeOffset? Since = null,
    DateTimeOffset? Until = null, Guid? Session = null, Guid? Operation = null, string? Track = null,
    bool IncludeTrackIds = false, Guid? Capture = null, bool IncludeComments = false,
    IReadOnlySet<string>? Tracks = null, bool ErrorsOnly = false,
    DiagnosticFailureSource FailureSources = DiagnosticFailureSource.All);

internal sealed record DiagnosticSummary(long StoredBytes, int Events, long SelectedBytes, DiagnosticEvent[] Recent);

internal readonly record struct DiagnosticExportProgress(double Fraction, string Stage);

internal sealed partial class DiagnosticSession
{
    private const string TrackEvidencePath = "analyzer/track-report.zip";

    internal static async Task<string> PreviewArchiveAsync(Stream source, CancellationToken token)
    {
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var entry = archive.GetEntry("summary.md") ?? archive.GetEntry("manifest.txt") ?? archive.GetEntry("README.txt");
        if (entry is null || entry.Length > 64 * 1024) throw new InvalidDataException("Сводка архива LavPulse недоступна.");
        await using var data = entry.Open();
        using var reader = new StreamReader(data);
        char[] text = new char[64 * 1024 + 1];
        int length = await reader.ReadBlockAsync(text.AsMemory(), token).ConfigureAwait(false);
        if (length == text.Length) throw new InvalidDataException("Сводка архива превышает допустимый размер.");
        return new string(text, 0, length);
    }

    public async Task<DiagnosticSummary> InspectAsync(DiagnosticSelection selection, CancellationToken token)
    {
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var files = LogFiles();
            long bytes = 0;
            int events = 0;
            var recent = new PriorityQueue<DiagnosticEvent, (DateTimeOffset, long)>();
            foreach (var file in files)
            {
                if (!SelectedFile(file, selection.Categories)) continue;
                await foreach (var (line, entry) in ReadAsync(file, selection, token).ConfigureAwait(false))
                {
                    bytes += Encoding.UTF8.GetByteCount(line) + 1;
                    events++;
                    recent.Enqueue(entry, (entry.Utc, entry.ElapsedTicks));
                    if (recent.Count > 30) recent.Dequeue();
                }
            }
            return new(files.Sum(file => file.Length), events, bytes,
                recent.UnorderedItems.Select(item => item.Element).OrderByDescending(item => item.Utc)
                    .ThenByDescending(item => item.ElapsedTicks).ToArray());
        }
        finally { _storage.Release(); }
    }

    public async Task ExportAsync(string path, DiagnosticSelection selection, CancellationToken token,
        DiagnosticArchiveContext? context = null, IProgress<DiagnosticExportProgress>? progress = null,
        string? trackEvidence = null, bool includesOriginalAudio = false)
    {
        token.ThrowIfCancellationRequested();
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        bool created = false;
        try
        {
            await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32 * 1024, FileOptions.Asynchronous))
            {
                created = true;
                using var archive = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
                await WriteArchiveAsync(archive, selection, context, progress, trackEvidence, includesOriginalAudio, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private async Task WriteArchiveAsync(ZipArchive archive, DiagnosticSelection selection, DiagnosticArchiveContext? context,
        IProgress<DiagnosticExportProgress>? progress, string? trackEvidence, bool includesOriginalAudio, CancellationToken token)
    {
        var entries = new List<DiagnosticArchiveEntry>();
        var categories = Categories.Where(category => (selection.Categories & category) != 0).ToArray();
        int records = 0, warnings = 0, errors = 0, anomalies = 0;
        var recentIssues = new PriorityQueue<DiagnosticEvent, DateTimeOffset>();
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var files = LogFiles();
            for (int i = 0; i < categories.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var category = categories[i];
                progress?.Report(new(.65 * i / categories.Length, "events"));
                string name = $"events/{category}.jsonl";
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var target = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                int count = 0;
                long length = 0;
                foreach (var file in files.Reverse())
                {
                    if (!SelectedFile(file, category)) continue;
                    await foreach (var (_, entry) in ReadAsync(file, selection, token).ConfigureAwait(false))
                    {
                        var exported = Redact(entry, selection);
                        byte[] bytes = SerializeEvent(exported);
                        await target.WriteAsync(bytes, token).ConfigureAwait(false);
                        await target.WriteAsync(Newline, token).ConfigureAwait(false);
                        hash.AppendData(bytes);
                        hash.AppendData(Newline);
                        length += bytes.Length + Newline.Length;
                        count++;
                        if (exported.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Critical) errors++;
                        if (exported.Severity == DiagnosticSeverity.Warning) warnings++;
                        if (exported.Severity == DiagnosticSeverity.Anomaly) anomalies++;
                        if (exported.Severity != DiagnosticSeverity.Information)
                        {
                            recentIssues.Enqueue(exported, exported.Utc);
                            if (recentIssues.Count > 12) recentIssues.Dequeue();
                        }
                    }
                }
                records += count;
                entries.Add(new(name, count, length, Convert.ToHexStringLower(hash.GetHashAndReset())));
            }
        }
        finally { _storage.Release(); }

        var environment = context?.Environment ?? DiagnosticEnvironment.Read(_appVersion);
        byte[] environmentJson = JsonSerializer.SerializeToUtf8Bytes(environment, DiagnosticJson.Default.DiagnosticEnvironment);
        entries.Add(await WriteSmallAsync(archive, "environment.json", environmentJson, token).ConfigureAwait(false));
        byte[] configJson = JsonSerializer.SerializeToUtf8Bytes(context?.Configuration ?? [], DiagnosticJson.Default.DictionaryStringString);
        entries.Add(await WriteSmallAsync(archive, "configuration.json", configJson, token).ConfigureAwait(false));
        var summary = new StringBuilder("# LavPulse diagnostics\n\n")
            .AppendLine($"Records: {records}. Warnings: {warnings}. Errors or critical failures: {errors}. Anomaly observations: {anomalies}.")
            .AppendLine($"Discarded records in the exporting session: {DroppedRecords}.")
            .AppendLine("Anomaly observations describe measured symptoms. The event journal gives their surrounding context.");
        if (context?.CurrentAutomix is { RecentStarts.Length: > 0 } automix && IncludesCurrentAutomixTrace(selection))
        {
            entries.Add(await WriteSmallAsync(archive, IntelligentAutoMixTracePath, SerializeIntelligentAutoMixTrace(automix), token)
                .ConfigureAwait(false));
            int completed = automix.RecentStarts.Count(start => start.CompletionObserved);
            int withGaps = automix.RecentStarts.Count(start => start.CompletedReplacedFrames > 0);
            summary.AppendLine($"\nRecent intelligent automix starts from the exporting playback session: {automix.RecentStarts.Length}. " +
                $"Observed queue promotions: {completed}; completed overlaps with substituted PCM: {withGaps}. " +
                "(Bounded numeric snapshot, not journal records or a listening-quality measurement.)");
        }
        foreach (var issue in recentIssues.UnorderedItems.Select(item => item.Element).OrderByDescending(item => item.Utc))
        {
            summary.AppendLine($"- {issue.Utc:O} · {issue.Severity} · {SafeCode(issue.Event)}");
        }
        entries.Add(await WriteSmallAsync(archive, "summary.md", Encoding.UTF8.GetBytes(summary.ToString()), token).ConfigureAwait(false));
        if (trackEvidence is not null)
        {
            progress?.Report(new(.7, "track-evidence"));
            entries.Add(await WriteTrackEvidenceAsync(archive, trackEvidence, token).ConfigureAwait(false));
        }
        progress?.Report(new(.99, "manifest"));
        var manifest = new DiagnosticArchiveManifest("LavPulse.Diagnostics", 2, 2, DateTimeOffset.UtcNow, Id,
            DroppedRecords, categories.Select(category => category.ToString()).ToArray(), selection.Since, selection.Until,
            selection.Session, selection.Operation, selection.Capture, selection.IncludeTrackIds, selection.IncludeComments,
            trackEvidence is not null, trackEvidence is not null && includesOriginalAudio,
            records, warnings, errors, anomalies, new()
            {
                ["elapsedTicks"] = "monotonic ticks since the application session started. Divide by clockFrequency",
                ["utc"] = "UTC wall clock", ["*Ms"] = "milliseconds", ["*Bytes"] = "bytes",
                ["*Frames"] = "PCM sample frames at the event's sampleRateHz", ["*Fps"] = "updates per second",
                ["*Bpm"] = "beats per minute", ["*Seconds"] = "seconds"
            }, entries.ToArray(), Enum.GetValues<DiagnosticFailureSource>()
                .Where(source => source is not (DiagnosticFailureSource.None or DiagnosticFailureSource.All) &&
                    (selection.FailureSources & source) != 0).Select(source => source.ToString()).ToArray());
        await using var output = archive.CreateEntry("manifest.json", CompressionLevel.Fastest).Open();
        await JsonSerializer.SerializeAsync(output, manifest, DiagnosticJson.Default.DiagnosticArchiveManifest, token).ConfigureAwait(false);
    }

    private static DiagnosticEvent Redact(DiagnosticEvent entry, DiagnosticSelection selection) => entry with
    {
        Track = selection.IncludeTrackIds && DiagnosticText.IsTrackId(entry.Track.AsSpan()) ? entry.Track : null,
        Detail = entry.Event is "capture.marker" or "capture.problem"
            ? selection.IncludeComments && entry.Detail is { } note ? DiagnosticText.Note(note) : null
            : entry.Detail is { } detail ? DiagnosticText.Note(detail) : null,
        Severity = entry.EffectiveSeverity
    };

    private static string SafeCode(string text) => new(DiagnosticText.Limit(text, 80)
        .Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-').ToArray());

    private static async Task<DiagnosticArchiveEntry> WriteSmallAsync(ZipArchive archive, string name, byte[] contents,
        CancellationToken token)
    {
        await using var output = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
        await output.WriteAsync(contents, token).ConfigureAwait(false);
        return new(name, 0, contents.Length, Convert.ToHexStringLower(SHA256.HashData(contents)));
    }

    private static async Task<DiagnosticArchiveEntry> WriteTrackEvidenceAsync(ZipArchive archive, string path, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = archive.CreateEntry(TrackEvidencePath, CompressionLevel.NoCompression).Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        long total = 0;
        try
        {
            while (await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is > 0 and var read)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                hash.AppendData(buffer.AsSpan(0, read));
                total += read;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return new(TrackEvidencePath, 0, total, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    public async Task<DiagnosticCaptureInfo[]> ListSessionsAsync(CancellationToken token)
    {
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var sessions = new Dictionary<(Guid Session, Guid? Capture), DiagnosticCaptureInfo>();
            var ends = new Dictionary<(Guid Session, Guid? Capture), DateTimeOffset>();
            var selection = new DiagnosticSelection(DiagnosticCategory.All);
            foreach (var file in LogFiles())
            {
                await foreach (var (_, entry) in ReadAsync(file, selection, token).ConfigureAwait(false))
                {
                    if (entry.Event == "capture.recovered") continue;
                    Update(entry.Session, null, entry, entry.Event == "session.end");
                    if (entry.Capture is { } capture)
                        Update(entry.Session, capture, entry, entry.Event == "capture.end");
                }
            }
            return sessions.Values.Select(item => item with { Ended = ends.TryGetValue((item.Session, item.Capture), out var end) &&
                    (item.Capture.HasValue || end >= item.LastUtc) })
                .OrderByDescending(item => item.LastUtc).ToArray();

            void Update(Guid session, Guid? capture, DiagnosticEvent entry, bool ended)
            {
                var key = (session, capture);
                if (sessions.TryGetValue(key, out var item))
                    sessions[key] = item with
                    {
                        StartedUtc = entry.Utc < item.StartedUtc ? entry.Utc : item.StartedUtc,
                        LastUtc = entry.Utc > item.LastUtc ? entry.Utc : item.LastUtc
                    };
                else if (sessions.Count < 128) sessions.Add(key, new(session, capture, entry.Utc, entry.Utc, false));
                else return;
                if (ended && (!ends.TryGetValue(key, out var end) || entry.Utc > end)) ends[key] = entry.Utc;
            }
        }
        finally { _storage.Release(); }
    }

    public async Task ObservePreviousSessionAsync(CancellationToken token)
    {
        if (Options.Level == DiagnosticLevel.Off) return;
        var sessions = await ListSessionsAsync(token).ConfigureAwait(false);
        var previous = sessions.FirstOrDefault(entry => entry.Session != Id && entry.Capture is null);
        if (previous is null || previous.Ended) return;
        if (Volatile.Read(ref _disposed) != 0 || Options.Level == DiagnosticLevel.Off) return;
        Enqueue(CreateEvent(DiagnosticCategory.System, "session.incomplete", operation: previous.Session,
            severity: DiagnosticSeverity.Warning), lifecycle: true);
        foreach (var capture in sessions.Where(item => item.Session == previous.Session && item.Capture.HasValue && !item.Ended))
        {
            Enqueue(CreateEvent(DiagnosticCategory.System, "capture.recovered", operation: previous.Session,
                severity: DiagnosticSeverity.Warning) with { Capture = capture.Capture }, lifecycle: true);
        }
    }

    private static bool SelectedFile(FileInfo file, DiagnosticCategory categories) =>
        Categories.Any(category => (categories & category) != 0 && file.Name.EndsWith($"_{category}.jsonl", StringComparison.Ordinal));

    private static async IAsyncEnumerable<(string Line, DiagnosticEvent Event)> ReadAsync(FileInfo file,
        DiagnosticSelection selection, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        // Segments are bounded while writing. Skip an oversized file before asking StreamReader for any line.
        if (file.Length > SegmentBytes + MaxRecordBytes) yield break;
        using var reader = file.OpenText();
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (line.Length > MaxRecordBytes) continue;
            DiagnosticEvent entry;
            try { entry = JsonSerializer.Deserialize(line, DiagnosticJson.Default.DiagnosticEvent); }
            catch (JsonException) { continue; }
            if (entry.Session == Guid.Empty || string.IsNullOrEmpty(entry.Event) || (entry.Category & selection.Categories) == 0 ||
                selection.Since is { } since && entry.Utc < since || selection.Until is { } until && entry.Utc > until ||
                selection.Session is { } session && entry.Session != session || selection.Operation is { } operation && entry.Operation != operation ||
                selection.Capture is { } capture && entry.Capture != capture ||
                selection.Track is { } track && !string.Equals(entry.Track, track, StringComparison.OrdinalIgnoreCase) ||
                selection.Tracks is { } tracks && (entry.Track is null || !tracks.Contains(entry.Track)) ||
                selection.ErrorsOnly && entry.Category != DiagnosticCategory.Error ||
                entry.Category == DiagnosticCategory.Error && (entry.EffectiveFailureSource & selection.FailureSources) == 0)
                continue;
            yield return (line, entry);
        }
    }
}

