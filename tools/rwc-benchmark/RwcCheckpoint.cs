using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed record RwcTrackSummary(string Id, string Archive, string Entry, string Sha256, double Duration,
    int NativeRate, int NativeChannels, int Bits, string AnnotationStatus, string? AnnotationError,
    int AnnotationOriginalCount, int AnnotationOutsideTailCount, int AnnotationClippedCount, double? ReferenceBpm,
    double? Bpm, double? Confidence, double AnalysisMs, double RealTimeFactor, bool? AuditTruncated,
    Dictionary<string, Dictionary<string, BeatScore>>? Scores, string? Details);

internal sealed class RwcCheckpoint : IDisposable
{
    internal static readonly JsonSerializerOptions ReportJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private readonly string _run;
    private readonly string _directory;
    private readonly FileStream _lock;

    internal string WorkingWave => Path.Combine(_directory, "active.wav");

    private RwcCheckpoint(string run, string directory, FileStream runLock) =>
        (_run, _directory, _lock) = (run, directory, runLock);

    private sealed record Signature(int Format, RwcReportMode Mode, bool Quick, bool ClipReferenceTail,
        string? AnnotationCommit, string? Inventory, string Build, string Framework, string Os, Architecture Architecture);

    internal sealed record Input(string ArchiveSha256, string Entry, string ReferenceSha256);

    private sealed record Completion(Input Input, string Summary, string SummarySha256, string? DetailSha256);

    internal static async Task<RwcCheckpoint> OpenAsync(string run, RwcOptions options, HashSet<string>? ids,
        CancellationToken token)
    {
        string directory = Path.Combine(run, ".checkpoint");
        Directory.CreateDirectory(directory);
        var runLock = new FileStream(Path.Combine(directory, "run.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        try
        {
            var binaries = new List<string>();
            foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Order(StringComparer.Ordinal))
                binaries.Add(Path.GetFileName(file) + " " + await FileDigestAsync(file, token));
            var signature = new Signature(1, options.Mode, options.Quick, options.ClipReferenceTail,
                Environment.GetEnvironmentVariable("LAVPULSE_RWC_ANNOTATION_COMMIT"),
                ids is null ? null : TextDigest(string.Join('\n', ids.Select(x => x.ToUpperInvariant()).Order(StringComparer.Ordinal))),
                TextDigest(string.Join('\n', binaries)), RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture);
            string path = Path.Combine(directory, "session.json");
            if (File.Exists(path))
            {
                var existing = JsonSerializer.Deserialize<Signature>(await File.ReadAllTextAsync(path, token));
                if (existing != signature)
                    throw new InvalidDataException("Checkpoint settings, metadata inventory or analyzer build changed. Choose a new --resume name.");
            }
            else
            {
                if (Directory.EnumerateFileSystemEntries(run).Any(entry => entry != directory))
                    throw new InvalidDataException("The report directory already contains files and has no checkpoint session.");
                await WriteJsonAsync(path, signature, null, token, durable: true);
            }
            var checkpoint = new RwcCheckpoint(run, directory, runLock);
            File.Delete(checkpoint.WorkingWave);
            return checkpoint;
        }
        catch
        {
            runLock.Dispose();
            throw;
        }
    }

    internal async Task<RwcTrackSummary?> RestoreAsync(string id, string archive, Input input,
        string? details, CancellationToken token)
    {
        string marker = Marker(id);
        try
        {
            var file = new FileInfo(marker);
            if (!file.Exists || file.Length > 1024 * 1024) return null;
            var saved = JsonSerializer.Deserialize<Completion>(await File.ReadAllTextAsync(marker, token));
            if (saved is null || saved.Input != input || saved.Summary is null ||
                TextDigest(saved.Summary) != saved.SummarySha256)
                return null;
            var summary = JsonSerializer.Deserialize<RwcTrackSummary>(saved.Summary, ReportJson);
            if (summary is null || summary.Id != id || summary.Archive != archive || summary.Entry != input.Entry ||
                summary.Details != details || (summary.AnnotationStatus == "ok" &&
                    (summary.Scores is null || !summary.Scores.TryGetValue("confirmed", out var confirmed) ||
                        !confirmed.ContainsKey("at70ms"))))
                return null;
            if (details is null ? saved.DetailSha256 is not null : saved.DetailSha256 is null ||
                await FileDigestAsync(Path.Combine(_run, details), token) != saved.DetailSha256)
                return null;
            return summary;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal async Task WriteAsync(RwcTrackSummary summary, Input input, CancellationToken token)
    {
        string? detailDigest = summary.Details is null ? null :
            await FileDigestAsync(Path.Combine(_run, summary.Details), token);
        string json = JsonSerializer.Serialize(summary, ReportJson);
        var completion = new Completion(input, json, TextDigest(json), detailDigest);
        await WriteJsonAsync(Marker(summary.Id), completion, null, token, durable: true);
    }

    internal static async Task WriteJsonAsync<T>(string path, T value, JsonSerializerOptions? options,
        CancellationToken token, bool durable)
    {
        string temporary = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, value, options, token);
                if (durable) stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private string Marker(string id) => Path.Combine(_directory, id + ".json");

    private static string TextDigest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task<string> FileDigestAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }

    public void Dispose() => _lock.Dispose();
}
