using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

/// <summary>Indicative BPM from human taps, never a replacement for the audio-analysis BeatGrid.</summary>
internal readonly record struct ManualTapTempoSection(long StartFrame, long EndFrame, double? EstimatedBpm,
    int TapCount, int InferredMissedBeats);

internal static class ManualTapTempoAnalyzer
{
    private const int MaxTapsPerWindow = 16;
    private const double MinBpm = 40;
    private const double MaxBpm = 240;

    public static ManualTapTempoSection[] Analyze(IReadOnlyList<ManualBeatTap> taps)
    {
        if (taps.Count == 0) return [];
        var sections = new List<ManualTapTempoSection>();
        foreach (var pass in ManualTapPasses.Split(taps))
        {
            for (int from = 0; from < pass.Length;)
            {
                int end = Math.Min(from + MaxTapsPerWindow, pass.Length);
                var chunk = pass.AsSpan(from, end - from);
                var (bpm, missing) = Estimate(chunk);
                sections.Add(new(chunk[0].Frame, chunk[^1].Frame, bpm, chunk.Length, missing));
                if (end == pass.Length) break;
                from = end - 1; // Preserve the connecting interval between adjacent tempo windows.
            }
        }
        return sections.ToArray();
    }

    private static (double? Bpm, int Missing) Estimate(ReadOnlySpan<ManualBeatTap> taps)
    {
        if (taps.Length < 4) return (null, 0);
        Span<double> intervals = stackalloc double[taps.Length - 1];
        for (int i = 0; i < intervals.Length; i++)
            intervals[i] = (taps[i + 1].Frame - taps[i].Frame) / (double)PlaybackFormat.SampleRate;
        int minimumAligned = (int)Math.Ceiling(intervals.Length * .65);
        double bestScore = double.PositiveInfinity;
        double? bestBpm = null;
        int bestSkipped = 0;
        for (double bpm = MinBpm; bpm <= MaxBpm; bpm += .5)
        {
            double period = 60d / bpm;
            double cost = 0;
            int aligned = 0, missed = 0;
            foreach (double interval in intervals)
            {
                double cycles = interval / period;
                int beats = Math.Clamp((int)Math.Round(cycles), 1, 4);
                double error = Math.Abs(cycles - beats);
                cost += Math.Min(1, error * error * 5) + (beats - 1) * .025;
                if (error <= .25)
                {
                    aligned++;
                    missed += beats - 1;
                }
            }
            if (aligned < minimumAligned) continue;
            if (cost >= bestScore) continue;
            bestScore = cost;
            bestBpm = bpm;
            bestSkipped = missed;
        }
        if (bestBpm is null) return (null, 0);
        // Report a descriptive estimate only: human timing reaction and output codec
        // latency mean this cannot establish frame-accurate positions.
        return (bestBpm, bestSkipped);
    }
}
