using System.Diagnostics;

namespace Laveyana.LavPulse.Diagnostics;

internal sealed class DiagnosticAnomalies
{
    private readonly Dictionary<string, (long Start, int Count)> _failures = [];
    private double _previousFps, _frameTarget;
    private int _lowFrameWindows, _risingMemoryWindows;
    private long _previousMemory, _memoryBaseline, _lastDrop, _lastGrowth;

    internal bool RepeatedFailure(string code, long now)
    {
        lock (_failures)
        {
            if (!_failures.TryGetValue(code, out var previous))
            {
                if (_failures.Count == 64) return false;
                previous = (now, 0);
            }
            if (Stopwatch.GetElapsedTime(previous.Start, now).TotalSeconds >= 60) previous = (now, 0);
            int count = Math.Min(4, previous.Count + 1);
            _failures[code] = (previous.Start, count);
            return count == 3;
        }
    }

    internal string? FrameRate(double observed, double target, long now)
    {
        bool available = target > 0 && double.IsFinite(observed);
        if (!available || Math.Abs(target - _frameTarget) > 1)
        {
            _previousFps = 0;
            _lowFrameWindows = 0;
        }
        _frameTarget = target;
        if (!available) return null;
        bool sudden = _previousFps >= .8 * target && observed < .6 * _previousFps;
        _previousFps = observed;
        _lowFrameWindows = observed < .75 * target ? Math.Min(3, _lowFrameWindows + 1) : 0;
        if (!sudden && _lowFrameWindows != 3 || _lastDrop != 0 && Stopwatch.GetElapsedTime(_lastDrop, now).TotalSeconds < 60)
            return null;
        _lastDrop = now;
        return sudden ? "frames.sudden-drop" : "frames.sustained-low";
    }

    internal static double FrameTarget(double displayRefresh, int requestedLimit)
    {
        if (double.IsFinite(displayRefresh) && displayRefresh > 0)
            return requestedLimit > 0 ? Math.Min(displayRefresh, requestedLimit) : displayRefresh;
        return Math.Max(0, requestedLimit);
    }

    internal bool MemoryGrowth(long bytes, long now)
    {
        const long step = 4 * 1024 * 1024;
        const long threshold = 64 * 1024 * 1024;
        bool rising = _previousMemory > 0 && bytes >= _previousMemory + step;
        if (!rising) { _memoryBaseline = bytes; _risingMemoryWindows = 0; }
        else _risingMemoryWindows = Math.Min(3, _risingMemoryWindows + 1);
        _previousMemory = bytes;
        if (_risingMemoryWindows < 3 || bytes - _memoryBaseline < threshold ||
            _lastGrowth != 0 && Stopwatch.GetElapsedTime(_lastGrowth, now).TotalMinutes < 2) return false;
        _lastGrowth = now;
        return true;
    }
}
