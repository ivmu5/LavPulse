using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Laveyana.Audio.Analysis.Rhythm;
using Laveyana.Audio.Playback;

internal sealed class AutomixStudyInputException(string message) : Exception(message)
{
}

/// <summary>Reads only the confirmed machine rhythm projection from diagnostic reports.
/// Track identities are used only to reject duplicate reports, and are never retained in the projection.</summary>
internal static class AutomixStudyArchive
{
    internal const int MaximumTracks = 64;
    internal const string NestedReport = "analyzer/track-report.zip";
    private const string SummaryName = "rhythm-summary.json";
    private const int MaximumEntries = 8192;
    private const long MaximumArchiveBytes = 256L * 1024 * 1024;
    private const long MaximumNestedBytes = 128L * 1024 * 1024;
    private const int MaximumSummaryBytes = 64 * 1024;
    private const int MaximumTableBytes = 1024 * 1024;
    private const int MaximumBeats = 32768;
    private const int MaximumSections = 4096;
    private const int MaximumTotalBeats = 131072;
    private const int MaximumTotalSections = 16384;
    private const long MaximumFrames = 24L * 60 * 60 * PlaybackFormat.SampleRate;

    internal static CachedTrack[] Read(string archivePath)
    {
        try
        {
            using var input = File.OpenRead(archivePath);
            Check(input.Length <= MaximumArchiveBytes, "Archive exceeds the study byte limit.");
            using var archive = new ZipArchive(input, ZipArchiveMode.Read);
            var entries = Index(archive);
            if (!entries.TryGetValue(NestedReport, out var nested)) return ReadTracks(entries);
            Check(!entries.Keys.Any(IsSummary), "Ambiguous standalone and nested reports.");
            // The nested ZIP must be seekable. Copy bounded compressed report bytes
            // to a temporary file, not to an unbounded allocation or an archive path.
            string temporary = Path.Combine(Path.GetTempPath(), $"lavpulse-study-{Guid.NewGuid():N}.zip");
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
                BufferSize = 32 * 1024, Options = FileOptions.DeleteOnClose
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var copy = new FileStream(temporary, options);
            CopyBounded(nested, copy, MaximumNestedBytes);
            copy.Position = 0;
            using var report = new ZipArchive(copy, ZipArchiveMode.Read, leaveOpen: true);
            return ReadTracks(Index(report));
        }
        catch (AutomixStudyInputException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
            ex is UnauthorizedAccessException || ex is JsonException ||
            ex is ArgumentException || ex is NotSupportedException)
        {
            // Do not leak caller paths, ZIP entry names, track IDs, or payloads.
            throw new AutomixStudyInputException("Unable to read a well-formed diagnostic ZIP.");
        }
    }

    private static Dictionary<string, ZipArchiveEntry> Index(ZipArchive archive)
    {
        Check(archive.Entries.Count <= MaximumEntries, "Archive exceeds the study entry limit.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
            Check(entries.TryAdd(entry.FullName, entry), "Archive contains duplicate entry names.");
        return entries;
    }

    private static bool IsSummary(string key) =>
        key == SummaryName || key.EndsWith("/" + SummaryName, StringComparison.Ordinal);

    private static CachedTrack[] ReadTracks(Dictionary<string, ZipArchiveEntry> entries)
    {
        var summaries = entries.Keys.Where(IsSummary).Order(StringComparer.Ordinal).ToArray();
        Check(summaries.Length > 0, "No supported rhythm summaries were found.");
        Check(summaries.Length <= MaximumTracks, "Archive exceeds the study track limit.");
        var tracks = new CachedTrack[summaries.Length];
        var identities = new HashSet<string>(StringComparer.Ordinal);
        int totalBeats = 0, totalSections = 0;
        for (int i = 0; i < summaries.Length; i++)
        {
            string key = summaries[i];
            string prefix = key[..^SummaryName.Length];
            using var bytes = ReadEntry(entries[key], MaximumSummaryBytes);
            using var document = JsonDocument.Parse(bytes);
            var summary = document.RootElement;
            Check(summary.ValueKind == JsonValueKind.Object, "Invalid rhythm summary.");
            var properties = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in summary.EnumerateObject())
                Check(properties.Add(property.Name), "Rhythm summary contains duplicate properties.");

            Check(Integer(summary, "schemaVersion") == 1, "Unsupported rhythm summary schema.");
            Check(Integer(summary, "sampleRateHz") == PlaybackFormat.SampleRate,
                "Non-canonical rhythm sample rate.");
            long frames = Integer(summary, "audioFrames");
            Check(frames > 0 && frames <= MaximumFrames, "Invalid or oversized track timeline.");
            string identity = String(summary, "track");
            Check(identities.Add(identity), "Duplicate track report identity.");
            string outcome = String(summary, "outcome");
            Check(outcome is "grid" or "low-confidence" or "no-estimate", "Invalid rhythm summary outcome.");

            int beatCount = Count(summary, "beats", MaximumBeats);
            int sectionCount = Count(summary, "tempoSections", MaximumSections);
            totalBeats += beatCount;
            totalSections += sectionCount;
            Check(totalBeats <= MaximumTotalBeats && totalSections <= MaximumTotalSections,
                "Archive exceeds the cumulative rhythm row limit.");

            bool hasBpm = summary.TryGetProperty("bpm", out var bpmValue);
            bool hasConfidence = summary.TryGetProperty("confidence", out var confidenceValue);
            double bpm = hasBpm ? FiniteNumber(bpmValue) : 0;
            double confidence = hasConfidence ? FiniteNumber(confidenceValue) : 0;
            Check(bpm is >= 0 and <= 240 && confidence is >= 0 and <= 1, "Invalid rhythm summary values.");
            bool hasGridFields = hasBpm || hasConfidence || beatCount > 0 || sectionCount > 0;
            Check(!hasGridFields || hasConfidence, "Incomplete rhythm summary values.");

            string beatKey = prefix + "beats.csv", sectionKey = prefix + "sections.csv";
            bool requiresTables = hasGridFields || entries.ContainsKey(beatKey) || entries.ContainsKey(sectionKey);
            long[] beats = ReadRows(entries, beatKey, "frame", beatCount, requiresTables, ParseLong);
            TrackTempoSection[] sections = ReadRows(entries, sectionKey,
                "start_frame,end_frame_exclusive,bpm,confidence,onsets,matched_beats",
                sectionCount, requiresTables, ParseSection);

            TrackBeatGrid? grid = hasGridFields ? new TrackBeatGrid(bpm, beats.Length > 0 ? beats[0] : 0,
                (float)confidence, []) { BeatFrames = beats, Sections = sections } : null;
            // Do not repair invalid coordinates or infer missing beats/sections.
            // This validates the exported projection, not the original full manifest.
            Check(grid is null || RhythmAnalyzer.IsValid(grid, frames), "Malformed confirmed rhythm projection.");
            string projectedOutcome = grid is null || grid.Bpm <= 0 ? "no-estimate" :
                grid.HasBeatGrid ? "grid" : "low-confidence";
            Check(outcome == projectedOutcome, "Rhythm summary outcome disagrees with its projection.");

            // Unknown optional profile fields must remain unknown. No source path
            // or PCM file is needed by either planner's control-path method.
            tracks[i] = new CachedTrack("offline-study", "no-pcm", new TrackWaveform([], frames, PlaybackFormat.SampleRate)
            { Rhythm = grid });
        }
        return tracks;
    }

    private static T[] ReadRows<T>(Dictionary<string, ZipArchiveEntry> entries, string key, string header,
        int count, bool required, Func<string, T> parse)
    {
        if (!entries.TryGetValue(key, out var entry))
        {
            Check(!required && count == 0, "A required rhythm table is absent.");
            return [];
        }
        var result = new T[count];
        using var bytes = ReadEntry(entry, MaximumTableBytes);
        using var reader = new StreamReader(bytes, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        Check(reader.ReadLine() == header, "Unsupported rhythm table header.");
        for (int i = 0; i < count; i++)
        {
            string? line = reader.ReadLine();
            if (line is null) throw new AutomixStudyInputException("Rhythm table row count disagrees with summary.");
            Check(line.Length <= 256, "Rhythm table row exceeds the study limit.");
            result[i] = parse(line);
        }
        Check(reader.ReadLine() is null, "Rhythm table row count disagrees with summary.");
        return result;
    }

    private static TrackTempoSection ParseSection(string line)
    {
        string[] fields = line.Split(',');
        Check(fields.Length == 6, "Invalid tempo section row.");
        return new TrackTempoSection(ParseLong(fields[0]), ParseLong(fields[1]), ParseDouble(fields[2]),
            ParseFloat(fields[3]), ParseInt(fields[4]), ParseInt(fields[5]));
    }

    private static long ParseLong(string value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long result) ?
            result : throw new AutomixStudyInputException("Invalid rhythm frame coordinate.");

    private static int ParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ?
            result : throw new AutomixStudyInputException("Invalid rhythm count.");

    private static double ParseDouble(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) && double.IsFinite(result) ?
            result : throw new AutomixStudyInputException("Invalid tempo value.");

    private static float ParseFloat(string value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) && float.IsFinite(result) ?
            result : throw new AutomixStudyInputException("Invalid rhythm confidence.");

    private static long Integer(JsonElement summary, string name) =>
        summary.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out long result) ? result : throw new AutomixStudyInputException("Invalid rhythm summary integer.");

    private static int Count(JsonElement summary, string name, int maximum)
    {
        long count = Integer(summary, name);
        Check(count >= 0 && count <= maximum, "Invalid or oversized rhythm row count.");
        return (int)count;
    }

    private static string String(JsonElement summary, string name)
    {
        if (!summary.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { Length: > 0 and <= 256 } result || string.IsNullOrWhiteSpace(result))
            throw new AutomixStudyInputException("Invalid rhythm summary string.");
        return result;
    }

    private static double FiniteNumber(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double result) && double.IsFinite(result) ?
            result : throw new AutomixStudyInputException("Invalid rhythm summary number.");

    private static MemoryStream ReadEntry(ZipArchiveEntry entry, int limit)
    {
        var output = new MemoryStream();
        try
        {
            CopyBounded(entry, output, limit);
            output.Position = 0;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static void CopyBounded(ZipArchiveEntry entry, Stream destination, long limit)
    {
        Check(entry.Length >= 0 && entry.Length <= limit, "Rhythm report entry exceeds the study byte limit.");
        using var input = entry.Open();
        byte[] buffer = new byte[32 * 1024];
        long copied = 0;
        int read;
        while ((read = input.Read(buffer)) != 0)
        {
            copied += read;
            Check(copied <= limit, "Inflated rhythm report entry exceeds the study byte limit.");
            destination.Write(buffer, 0, read);
        }
        Check(copied == entry.Length, "Rhythm report entry length disagrees with its ZIP metadata.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new AutomixStudyInputException(message);
    }
}
