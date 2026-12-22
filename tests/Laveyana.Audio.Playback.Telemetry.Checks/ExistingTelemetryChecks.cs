using System.Diagnostics;
using Laveyana.Audio.Playback.Telemetry;

internal static partial class TelemetryChecks
{
    private static void CheckNativeOutputCounter()
    {
        NativeOutputCounter counter = default;
        Require(counter.Observe(100, 200) == 100 &&
            counter.Observe(0, 200) == 100 &&
            counter.Observe(50, 200) == 150 &&
            counter.Observe(500, 200) == 150 &&
            counter.Observe(510, 200) == 160,
            "Native counter reset or impossible progress corrupted the audible position.");
        NativeOutputCounter wrap = default;
        Require(wrap.Observe(0x70000000) == 0x70000000L &&
            wrap.Observe(0xE0000000) == 0xE0000000L &&
            wrap.Observe(0xFFFFFFF0) == 0xFFFFFFF0L &&
            wrap.Observe(0x10) == 0x100000010L,
            "Genuine unsigned counter wrap was lost.");
    }

    private static void CheckRenderMetrics()
    {
        var metrics = new PlaybackRenderMetrics();
        Require(metrics.Snapshot().Blocks == 0, "An empty audio histogram was populated.");
        long ticks = System.Diagnostics.Stopwatch.Frequency / 1000;
        metrics.Record(ticks, 1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) metrics.Record(ticks, 1024);
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Audio timing allocated managed memory.");
        metrics.Record(ticks * 70, 1024);
        var sampled = metrics.Snapshot();
        Require(sampled.Blocks == 10002 && sampled.LateBlocks == 1 &&
            sampled.MedianMs >= .999 && sampled.MedianMs <= 1.25 && sampled.MaxMs >= 69.9,
            "The audio timing histogram lost samples or missed a nominal deadline.");
        Console.WriteLine("OK: bounded allocation-free managed render histogram.");
    }

    private static void CheckRenderTimeline()
    {
        long period = Stopwatch.Frequency;
        // Warm both existing and rotating slots on a separate instance.
        // Never exclude or discard bytes from the measured instance.
        var warmTimeline = new PlaybackRenderTimeline(period, 1);
        var warmMetrics = new PlaybackRenderMetrics(warmTimeline);
        for (int i = 0; i < 20_000; i++)
            warmMetrics.Record(period / 500, 1024, (i / 32 + 1L) * period);
        _ = GC.GetAllocatedBytesForCurrentThread();
        var timeline = new PlaybackRenderTimeline(period, 1);
        var metrics = new PlaybackRenderMetrics(timeline);
        metrics.Record(period / 1000, 1024, period + 1);
        metrics.Record(period / 500, 1024, 2 * period);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++) metrics.Record(period / 500, 1024, 2 * period + 1);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(allocated == 0, $"Interval recording allocated {allocated} bytes on the audio thread.");
        var ranges = timeline.Snapshot(2 * period + 1);
        Require(ranges is [{ Index: 0, Timing.Blocks: 1 }, { Index: 1, Timing.Blocks: 10_001 }] &&
            ranges[0].Timing.MaxMs < 1.01 && ranges[1].Timing.MaxMs > 1.99,
            "Interval histograms mixed samples or lost their exact maxima.");
        before = GC.GetAllocatedBytesForCurrentThread();
        metrics.Record(period / 50, 64, 122 * period);
        metrics.Record(period / 20, 64, period + 1);
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(allocated == 0, $"Interval rollover or stale recording allocated {allocated} bytes.");
        ranges = timeline.Snapshot(122 * period);
        Require(ranges is [{ Index: 121, Timing.Blocks: 1, Timing.LateBlocks: 1 }] && timeline.Skipped == 1 &&
            metrics.Snapshot().Blocks == 10_004,
            "Ring rollover lost cumulative data or admitted a stale interval.");
        Console.WriteLine("OK: bounded audio interval histograms, independent maxima and allocation-free recording.");
    }
}
