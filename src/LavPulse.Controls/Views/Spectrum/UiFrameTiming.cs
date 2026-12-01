namespace Laveyana.LavPulse.Controls;

/// <summary>Aggregated callback or managed update time; measurements are not presented frames.</summary>
public readonly record struct UiFrameTiming(long Samples, double MeanMs, double P50Ms, double P95Ms,
    double P99Ms, double P999Ms, double MaxMs, long OverBudget30Fps, long OverBudget60Fps,
    long OverBudget90Fps, long OverBudget120Fps);

// Sampled and read on the UI thread, only during expanded diagnostics.
internal sealed class UiFrameHistogram
{
    private const double Step = .25;
    private readonly long[] _bins = new long[1001];
    private long _count, _over30, _over60, _over90, _over120;
    private double _sum, _max;

    internal void Record(double milliseconds)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0) return;
        int bin = (int)Math.Min(_bins.Length - 1, Math.Ceiling(milliseconds / Step));
        _bins[bin]++;
        _count++;
        _sum += milliseconds;
        _max = Math.Max(_max, milliseconds);
        if (milliseconds > 1000d / 30) _over30++;
        if (milliseconds > 1000d / 60) _over60++;
        if (milliseconds > 1000d / 90) _over90++;
        if (milliseconds > 1000d / 120) _over120++;
    }

    internal UiFrameTiming Snapshot()
    {
        if (_count == 0) return default;
        return new(_count, _sum / _count, Quantile(.5), Quantile(.95), Quantile(.99), Quantile(.999), _max,
            _over30, _over60, _over90, _over120);
    }

    private double Quantile(double fraction)
    {
        long rank = (long)Math.Ceiling(_count * fraction);
        long accumulated = 0;
        for (int bin = 0; bin < _bins.Length - 1; bin++)
        {
            accumulated += _bins[bin];
            if (accumulated >= rank) return Math.Min(bin * Step, _max);
        }
        return _max;
    }
}
