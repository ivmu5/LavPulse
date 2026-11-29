using System.Diagnostics;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckRenderTimeline()
    {
        long period = Stopwatch.Frequency;
        var timeline = new PlaybackRenderTimeline(period, 1);
        var metrics = new PlaybackRenderMetrics(timeline);
        metrics.Record(period / 1000, 1024, period + 1);
        metrics.Record(period / 500, 1024, 2 * period);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++) metrics.Record(period / 500, 1024, 2 * period + 1);
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Interval recording allocated on the audio thread.");
        var ranges = timeline.Snapshot(2 * period + 1);
        Require(ranges is [{ Index: 0, Timing.Blocks: 1 }, { Index: 1, Timing.Blocks: 10_001 }] &&
            ranges[0].Timing.MaxMs < 1.01 && ranges[1].Timing.MaxMs > 1.99,
            "Interval histograms mixed samples or lost their exact maxima.");
        metrics.Record(period / 50, 64, 122 * period);
        metrics.Record(period / 20, 64, period + 1);
        ranges = timeline.Snapshot(122 * period);
        Require(ranges is [{ Index: 121, Timing.Blocks: 1, Timing.LateBlocks: 1 }] && timeline.Skipped == 1 &&
            metrics.Snapshot().Blocks == 10_004,
            "Ring rollover lost cumulative data or admitted a stale interval.");
        Console.WriteLine("OK: bounded audio interval histograms, independent maxima and allocation-free recording.");
    }
}
