namespace Laveyana.Audio.Playback;

/// <summary>Logical byte partitions. Angles are in screen-space turns, starting at 12 o'clock.</summary>
public sealed record TrackStorageSlice(string Name, long Bytes, TrackStorageSlice[] Children);
public readonly record struct TrackStorageArc(TrackStorageSlice Slice, double Start, double End);

public static class TrackStorageChart
{
    public static TrackStorageSlice[] Build(TrackStorageReport report)
    {
        var analysis = new List<TrackStorageSlice>();
        long remaining = Math.Max(0, report.AnalysisBytes);
        foreach (var part in report.AnalysisParts)
        {
            if (part.Bytes <= 0 || part.Bytes > remaining) continue;
            analysis.Add(new(part.Name, part.Bytes, []));
            remaining -= part.Bytes;
        }
        if (remaining > 0 && analysis.Count > 0) analysis.Add(new("Неразобранные данные", remaining, []));
        return
        [
            new("Аудиофайл", Math.Max(0, report.AudioBytes ?? 0), []),
            new("PCM-кэш", Math.Max(0, report.PcmBytes), []),
            new("Анализ", Math.Max(0, report.AnalysisBytes), analysis.ToArray()),
            new("Метаданные", Math.Max(0, report.MetadataBytes), [])
        ];
    }

    public static TrackStorageArc[] Arcs(IEnumerable<TrackStorageSlice> slices)
    {
        var nonempty = slices.Where(s => s.Bytes > 0).ToArray();
        double total = nonempty.Sum(s => (double)s.Bytes);
        double start = 0;
        var arcs = new TrackStorageArc[nonempty.Length];
        for (int i = 0; i < arcs.Length; i++)
        {
            double end = i == arcs.Length - 1 ? 1 : Math.Clamp(start + nonempty[i].Bytes / total, start, 1);
            arcs[i] = new(nonempty[i], start, end);
            start = end;
        }
        return arcs;
    }

    public static int Hit(IReadOnlyList<TrackStorageArc> arcs, double turn)
    {
        if (!double.IsFinite(turn)) return -1;
        turn -= Math.Floor(turn);
        for (int i = 0; i < arcs.Count; i++)
            if (turn >= arcs[i].Start && turn < arcs[i].End) return i;
        return -1;
    }
}
