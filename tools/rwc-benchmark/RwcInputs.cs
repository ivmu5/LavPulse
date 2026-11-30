using System.Globalization;

internal enum RwcReportMode { Summary, Standard, Full }

internal sealed record RwcOptions(string Archives, string Annotations, string Output, RwcReportMode Mode,
    bool Quick, bool ClipReferenceTail, string? Metadata)
{
    internal static RwcOptions Parse(string[] args)
    {
        if (args.Length < 3) throw new ArgumentException("Expected three positional paths.");
        var mode = RwcReportMode.Full;
        bool quick = false, clip = false, specifiedMode = false;
        string? metadata = null;
        for (int i = 3; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--quick":
                    quick = true;
                    break;
                case "--clip-reference-tail":
                    clip = true;
                    break;
                case "--metadata" when i + 1 < args.Length:
                    metadata = Path.GetFullPath(args[++i]);
                    break;
                case "--report" when i + 1 < args.Length:
                    mode = args[++i].ToLowerInvariant() switch
                    {
                        "summary" => RwcReportMode.Summary,
                        "standard" => RwcReportMode.Standard,
                        "full" => RwcReportMode.Full,
                        _ => throw new ArgumentException("Unknown report mode.")
                    };
                    specifiedMode = true;
                    break;
                default:
                    throw new ArgumentException("Unknown or incomplete option: " + args[i]);
            }
        }
        if (quick && specifiedMode) throw new ArgumentException("--quick and --report cannot be combined.");
        return new(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), Path.GetFullPath(args[2]),
            quick ? RwcReportMode.Standard : mode, quick, clip, metadata);
    }
}

internal static class RwcCatalog
{
    internal const int Works = 315;
    internal const int Recordings = 328;

    internal static HashSet<string> Read(IEnumerable<string> lines)
    {
        using var rows = lines.GetEnumerator();
        if (!rows.MoveNext() || !rows.Current.TrimStart('\uFEFF').StartsWith("RWCID;", StringComparison.Ordinal))
            throw new InvalidDataException("Expected official RWC metadata with an RWCID column.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (rows.MoveNext())
        {
            if (string.IsNullOrWhiteSpace(rows.Current)) continue;
            string id = rows.Current.Split(';', 2)[0];
            if (!IsRecording(id) || !ids.Add(id))
                throw new InvalidDataException("Invalid or duplicate metadata recording identifier: " + id);
        }
        if (ids.Count != Recordings) throw new InvalidDataException($"Expected {Recordings} metadata recordings, got {ids.Count}.");
        return ids;
    }

    internal static bool IsRecording(string id) =>
        id.Length is 8 or 9 && id.StartsWith("RWC_", StringComparison.OrdinalIgnoreCase) &&
        "CGJPR".Contains(char.ToUpperInvariant(id[4])) &&
        char.IsAsciiDigit(id[5]) && char.IsAsciiDigit(id[6]) && char.IsAsciiDigit(id[7]) &&
        (id.Length == 8 || char.IsAsciiLetter(id[8]));

    internal static bool Complete(int successful, int failures, int unprocessed) =>
        successful == Recordings && failures == 0 && unprocessed == 0;
}

internal sealed record RwcReference(string Status, string? Error, double[] Beats, double[] Downbeats,
    int OriginalCount = 0, int OutsideTailCount = 0, int ClippedCount = 0)
{
    internal static RwcReference ReadFile(string path, double duration, bool clipTail)
    {
        try
        {
            return Read(File.ReadLines(path), duration, clipTail);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new("invalid", error.Message, [], []);
        }
    }

    internal static RwcReference Read(IEnumerable<string> lines, double duration, bool clipTail)
    {
        var entries = new List<(double Time, int Beat)>();
        double previous = -1;
        foreach (string line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var columns = line.Split(';');
            if (columns.Length < 2 || !double.TryParse(columns[0], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double time) ||
                !int.TryParse(columns[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int beat) ||
                !double.IsFinite(time) || time < 0 || time <= previous)
                return new("invalid", "Malformed, negative or unordered reference.", [], []);
            previous = time;
            entries.Add((time, beat));
        }
        int inside = entries.FindIndex(e => e.Time >= duration);
        if (inside < 0) inside = entries.Count;
        int outside = entries.Count - inside;
        if (entries.Count == 0 || (!clipTail && entries[^1].Time > duration + .1) ||
            (clipTail && outside > 0 && inside < 2))
            return new("invalid", "Empty or outside the accepted reference domain.", [], [], entries.Count, outside);
        int count = clipTail ? inside : entries.Count;
        var accepted = entries.Take(count);
        return new("ok", null, accepted.Select(e => e.Time).ToArray(),
            accepted.Where(e => e.Beat == 1).Select(e => e.Time).ToArray(), entries.Count, outside, entries.Count-count);
    }
}
