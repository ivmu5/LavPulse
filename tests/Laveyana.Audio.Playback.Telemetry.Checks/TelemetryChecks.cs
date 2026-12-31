using System.Diagnostics;
using Laveyana.Audio.Playback.Telemetry;

internal static partial class TelemetryChecks
{
    public static void Run()
    {
        CheckNativeOutputCounter();
        CheckRenderMetrics();
        CheckRenderTimeline();
        CheckSampleRateAndBounds();
        CheckConcurrentProducers();
        CheckPresentationHistory();
        CheckGradualPresentationDelay();
        Console.WriteLine("OK: standalone playback telemetry, native head, deadlines, concurrent metrics, presentation history and allocation-free recording.");
    }

    private static void CheckSampleRateAndBounds()
    {
        const int rate = 44100, frames = 441;
        long origin = Stopwatch.Frequency, deadline = origin * frames / rate;
        var timeline = new PlaybackRenderTimeline(origin, 1, rate);
        var metrics = new PlaybackRenderMetrics(timeline);
        var pressure = new PlaybackPressureCounter(rate);
        Require(metrics.SampleRate == rate && timeline.SampleRate == rate && pressure.SampleRate == rate,
            "Counters did not use the requested source rate.");
        metrics.Record(deadline, frames, origin);
        metrics.Record(deadline + 1, frames, origin);
        metrics.Record(-1, frames, origin);
        metrics.Record(deadline, 0, origin);
        pressure.Enabled = true;
        pressure.Record(deadline, frames);
        pressure.Record(deadline + 1, frames);
        pressure.Record(deadline + 1, 0);
        Require(pressure.Enabled && pressure.LateBlocks == 1, "Pressure counter used the canonical rate instead of the configured one.");
        pressure.Enabled = false;
        Require(!pressure.Enabled && pressure.LateBlocks == 1, "Disabling pressure feedback reset its cumulative count.");
        var stats = metrics.Snapshot();
        var intervals = timeline.Snapshot(origin);
        Require(stats.Blocks == 2 && stats.LateBlocks == 1 &&
            intervals is [{ Index: 0, Timing.Blocks: 2, Timing.LateBlocks: 1 }],
            "Cumulative and interval deadline definitions disagree.");
        Require(timeline.Snapshot(origin - 1).Length == 0, "A query before the origin exposed a future interval.");
        timeline.Record(2 * origin, -1, frames);
        timeline.Record(2 * origin, deadline, 0);
        timeline.Record(origin - 1, deadline, frames);
        Require(timeline.Snapshot(2 * origin) is [{ Index: 0, Timing.Blocks: 2 }],
            "Invalid direct timeline input created an empty interval.");
        Reject<ArgumentException>(() => _ = new PlaybackRenderMetrics(48000, timeline));
        Reject<ArgumentOutOfRangeException>(() => _ = new PlaybackRenderMetrics(0));
        Reject<ArgumentOutOfRangeException>(() => _ = new PlaybackPressureCounter(-1));
        Reject<ArgumentOutOfRangeException>(() => _ = new PlaybackRenderTimeline(-1, 1));
        Reject<ArgumentOutOfRangeException>(() => _ = new PlaybackRenderTimeline(0, 0));
        Reject<ArgumentOutOfRangeException>(() => _ = new PlaybackRenderTimeline(0, 61));
        Reject<ArgumentOutOfRangeException>(() => _ = new PlaybackRenderTimeline(0, 1, 0));
    }

    private static void CheckConcurrentProducers()
    {
        const int writes = 4096;
        long period = Stopwatch.Frequency;
        var metrics = new PlaybackRenderMetrics();
        long first = period / 10;
        Parallel.For(0, writes, i => metrics.Record(first + i, 1));
        var sampled = metrics.Snapshot();
        double maximum = (first + writes - 1) * 1000d / period;
        Require(sampled.Blocks == writes && sampled.LateBlocks == writes &&
            Math.Abs(sampled.MaxMs - maximum) < 1e-9 &&
            sampled.MedianMs <= sampled.P95Ms && sampled.P95Ms <= sampled.P99Ms &&
            sampled.P99Ms <= sampled.P999Ms && sampled.P999Ms <= sampled.MaxMs,
            "Concurrent producers lost histogram counts or the exact maximum.");

        var timeline = new PlaybackRenderTimeline(period, 1);
        Parallel.Invoke(
            () => Parallel.For(0, writes, _ => timeline.Record(period, period / 1000, 1024)),
            () =>
            {
                for (int i = 0; i < 128; i++)
                {
                    var partial = timeline.Snapshot(period);
                    Require(partial.Length <= 1 && (partial.Length == 0 || partial[0].Index == 0),
                        "Concurrent snapshot exposed an uncommitted interval.");
                }
            });
        var complete = timeline.Snapshot(period);
        Require(complete is [{ Index: 0 }] && complete[0].Timing.Blocks + timeline.Skipped == writes,
            "Concurrent interval recording silently lost samples.");
    }

    private static void CheckPresentationHistory()
    {
        var clock = new AudioPresentationHistory<FrameState>(new(0, -0L));
        clock.Append(100, new(100, -100));
        clock.Append(0, new(999, 999));
        clock.Append(-1, new(999, 999));
        Require(clock.PresentedFrame == 100 && clock.Read() == new FrameState(100, -100),
            "Render-clock fallback or empty-frame handling changed.");
        clock.ReportOutputPosition(50);
        Require(clock.PresentedFrame == 50 && clock.Read().Frame == 0, "Unplayed audio was presented prematurely.");
        clock.ReportOutputPosition(100);
        clock.SetDelay(1);
        Require(clock.PresentedFrame == 99 && clock.Read().Frame == 0, "Presentation delay was omitted.");
        clock.SetDelay(-1);
        Require(clock.Read().Frame == 100, "Negative delay was not clamped.");
        clock.ReportOutputPosition(-1);
        Require(clock.PresentedFrame == 0 && clock.Read().Frame == 0, "Negative playback position was not clamped.");
        clock.ReportOutputPosition(long.MaxValue);
        Require(clock.PresentedFrame == 100, "Render-clock fallback was not restored.");

        for (int i = 2; i <= 750; i++) clock.Append(100, new(i * 100, -i * 100));
        foreach (long frame in new long[] { 0, 23900, 24001, 36099, 70000, 74999, 75000, 80000 })
        {
            clock.ReportOutputPosition(frame);
            long expected = Math.Clamp(frame / 100 * 100, 23900, 75000);
            Require(clock.Read() == new FrameState(expected, -expected), "Wrapped generic history returned the wrong snapshot.");
        }
        clock.ReportOutputPosition(long.MaxValue);
        // Warm both ring writes and typed reads without excluding any bytes from the real measurement.
        for (int i = 0; i < 1024; i++) { clock.Append(1, new(i, -i)); _ = clock.Read(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) { clock.Append(1, new(i, -i)); _ = clock.Read(); }
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Presentation history allocated memory per frame update.");
        Parallel.Invoke(
            () => { for (int i = 0; i < 4096; i++) clock.Append(1, new(i, -i)); },
            () =>
            {
                for (int i = 0; i < 4096; i++)
                {
                    var snapshot = clock.Read();
                    Require(snapshot.Frame == -snapshot.Inverse, "Concurrent presentation read mixed two snapshots.");
                }
            });
    }

    private static void CheckGradualPresentationDelay()
    {
        var clock = new AudioPresentationHistory<FrameState>(new(0, 0));
        clock.ReportOutputPosition(0);
        for (int i = 1; i <= 20; i++) clock.Append(100, new(i * 100, -i * 100));
        clock.ReportOutputPosition(400);
        clock.SetDelayGradually(100);
        Require(clock.PresentedFrame == 400 && clock.DelayFrames == 0,
            "Changing delay immediately rewound the deck.");
        clock.ReportOutputPosition(500);
        Require(clock.PresentedFrame == 475 && clock.DelayFrames == 25,
            "Delay did not converge using actual device progress.");
        clock.ReportOutputPosition(500);
        clock.Append(100, new(2100, -2100));
        Require(clock.DelayFrames == 25, "Rendering ahead or a stalled device advanced the correction.");
        clock.ReportOutputPosition(800);
        Require(clock.PresentedFrame == 700 && clock.Read().Frame == 700 && clock.DelayFrames == 100,
            "Gradual correction never reached its target.");
        clock.SetDelayGradually(0);
        clock.ReportOutputPosition(900);
        Require(clock.PresentedFrame == 825 && clock.DelayFrames == 75,
            "Reducing delay skipped an excessive region.");
        clock.ReportOutputPosition(1200);
        Require(clock.PresentedFrame == 1200 && clock.Read().Frame == 1200 && clock.DelayFrames == 0,
            "Compensation did not converge back to the device head.");
        clock.SetDelayGradually(1);
        for (int i = 1201; i <= 1204; i++) clock.ReportOutputPosition(i);
        Require(clock.DelayFrames == 1 && clock.PresentedFrame == 1203,
            "Sub-block reports lost the fractional slew allowance.");
        clock.SetDelay(42);
        Require(clock.DelayFrames == 42 && clock.PresentedFrame == 1162,
            "Existing immediate delay API changed semantics.");

        var fallback = new AudioPresentationHistory<FrameState>(new(0, 0));
        fallback.SetDelayGradually(50);
        fallback.Append(200, new(200, -200));
        Require(fallback.DelayFrames == 50 && fallback.PresentedFrame == 150,
            "Render-only backend could not converge on additional delay.");
    }

    private readonly record struct FrameState(long Frame, long Inverse);

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Invalid input accepted: " + typeof(T).Name);
    }

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}

