using System.Diagnostics;

namespace Laveyana.Audio.Playback.Telemetry;

public readonly record struct RenderTiming(
    long Blocks, long LateBlocks, double MedianMs, double P95Ms, double P99Ms, double P999Ms, double MaxMs);

// Render writes fixed counters. A control thread can sample concurrently;
// the distribution is based on the buckets visible during that snapshot.
public sealed class PlaybackRenderMetrics
{
    private const int BinsPerSecond = 4000;
    private readonly long[] _bins = new long[257];
    private long _maximum, _late;
    private readonly PlaybackRenderTimeline? _timeline;

    public PlaybackRenderMetrics(PlaybackRenderTimeline? timeline = null)
        : this(timeline?.SampleRate ?? CanonicalPcmFormat.SampleRate, timeline) { }

    public PlaybackRenderMetrics(int sampleRate, PlaybackRenderTimeline? timeline = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (timeline is not null && timeline.SampleRate != sampleRate)
            throw new ArgumentException("Metrics and timeline must use the same sample rate.", nameof(timeline));
        SampleRate = sampleRate;
        _timeline = timeline;
    }

    public int SampleRate { get; }

    public void Record(long elapsedTicks, int frames, long completedAt = 0)
    {
        if (elapsedTicks < 0 || frames <= 0) return;
        int bin = elapsedTicks >= Stopwatch.Frequency
            ? _bins.Length - 1 : (int)Math.Min(_bins.Length - 1, elapsedTicks * BinsPerSecond / Stopwatch.Frequency);
        // Preserve the exact maximum even when several producers publish concurrently.
        long maximum = Volatile.Read(ref _maximum);
        while (elapsedTicks > maximum)
        {
            long observed = Interlocked.CompareExchange(ref _maximum, elapsedTicks, maximum);
            if (observed == maximum) break;
            maximum = observed;
        }
        Interlocked.Increment(ref _bins[bin]);
        if (elapsedTicks > Stopwatch.Frequency * frames / SampleRate)
            Interlocked.Increment(ref _late);
        _timeline?.Record(completedAt, elapsedTicks, frames);
    }

    internal void Clear()
    {
        Array.Clear(_bins);
        _maximum = _late = 0;
    }

    public RenderTiming Snapshot()
    {
        Span<long> bins = stackalloc long[_bins.Length];
        long total = 0;
        for (int i = 0; i < bins.Length; i++)
        {
            bins[i] = Volatile.Read(ref _bins[i]);
            total += bins[i];
        }

        double max = Volatile.Read(ref _maximum) * 1000d / Stopwatch.Frequency;
        return new(total, Volatile.Read(ref _late), Quantile(bins, total, .5, max),
            Quantile(bins, total, .95, max), Quantile(bins, total, .99, max),
            Quantile(bins, total, .999, max), max);
    }

    private static double Quantile(ReadOnlySpan<long> bins, long total, double fraction, double max)
    {
        if (total == 0) return 0;
        long rank = (long)Math.Ceiling(total * fraction);
        long cumulative = 0;
        for (int i = 0; i < bins.Length - 1; i++)
        {
            cumulative += bins[i];
            if (cumulative >= rank) return Math.Min(max, (i + 1) * 1000d / BinsPerSecond);
        }
        return max;
    }
}
