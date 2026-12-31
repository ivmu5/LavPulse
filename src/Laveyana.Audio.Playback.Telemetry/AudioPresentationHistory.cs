namespace Laveyana.Audio.Playback.Telemetry;

/// <summary>
/// Thread-safe ring of render-block immutable value snapshots indexed by cumulative output frames. The
/// device's playback-head position picks the state actually reaching the output rather
/// than the state already decoded several blocks ahead. No audio-thread allocations.
/// </summary>
public sealed class AudioPresentationHistory<TSnapshot> where TSnapshot : struct
{
    public const int Capacity = 512;
    private readonly (long Frame, TSnapshot Snapshot)[] _entries = new (long, TSnapshot)[Capacity];
    private readonly object _gate = new();
    private int _count = 1;
    private int _next = 1;
    private long _rendered;
    private long _played = long.MaxValue; // In-memory outputs without a device counter use rendered time.
    private long _delay;
    private long _targetDelay;
    private int _slewRemainder;

    public long DelayFrames
    {
        get { lock (_gate) return _delay; }
    }

    public AudioPresentationHistory(TSnapshot initial) => _entries[0] = (0, initial);

    public void SetDelay(long frames)
    {
        lock (_gate)
        {
            _delay = _targetDelay = Math.Max(0, frames);
            _slewRemainder = 0;
        }
    }

    /// <summary>Changes the target without rewinding or jumping the active presentation clock.</summary>
    public void SetDelayGradually(long frames)
    {
        lock (_gate)
        {
            long target = Math.Max(0, frames);
            if (_targetDelay == target) return;
            _targetDelay = target;
            _slewRemainder = 0;
        }
    }

    public void ReportOutputPosition(long frames)
    {
        lock (_gate)
        {
            bool adjust = _targetDelay != _delay && _played != long.MaxValue && frames != long.MaxValue;
            long previous = adjust ? OutputFrameUnsafe() : 0;
            _played = frames == long.MaxValue ? long.MaxValue : Math.Max(0, frames);
            // Do not advance the compensation when a backend first publishes
            // its clock or switches back to the render-only fallback.
            if (adjust) AdvanceDelay(OutputFrameUnsafe() - previous);
        }
    }

    public void Append(int frames, TSnapshot snapshot)
    {
        if (frames <= 0) return;
        lock (_gate)
        {
            bool adjust = _targetDelay != _delay;
            long previous = adjust ? OutputFrameUnsafe() : 0;
            _rendered += frames;
            if (adjust)
                AdvanceDelay(OutputFrameUnsafe() - previous);
            _entries[_next] = (_rendered, snapshot);
            _next = (_next + 1) % Capacity;
            _count = Math.Min(Capacity, _count + 1);
        }
    }

    public long PresentedFrame
    {
        get
        {
            lock (_gate) return PresentedFrameUnsafe();
        }
    }

    private long OutputFrameUnsafe() => _played == long.MaxValue ? _rendered : Math.Min(_played, _rendered);

    private long PresentedFrameUnsafe() => Math.Max(0, OutputFrameUnsafe() - _delay);

    private void AdvanceDelay(long advanced)
    {
        if (advanced <= 0 || _delay == _targetDelay) return;
        // Limit the correction to 25% of actual clock progress. Increasing
        // delay cannot make the presentation clock go backwards; decreasing
        // delay catches up gradually without skipping a large region.
        long budget = advanced / 4;
        int remainder = (int)(advanced % 4) + _slewRemainder;
        budget += remainder / 4;
        _slewRemainder = remainder % 4;
        if (_delay < _targetDelay)
            _delay += Math.Min(budget, _targetDelay - _delay);
        else
            _delay -= Math.Min(budget, _delay - _targetDelay);
        if (_delay == _targetDelay) _slewRemainder = 0;
    }

    public TSnapshot Read()
    {
        lock (_gate)
        {
            long target = PresentedFrameUnsafe();
            int oldest = (_next + Capacity - _count) % Capacity;
            int newest = (_next + Capacity - 1) % Capacity;
            if (target >= _entries[newest].Frame) return _entries[newest].Snapshot;
            if (target <= _entries[oldest].Frame) return _entries[oldest].Snapshot;
            // Search the logical order of the ring even after it wraps.
            // Keep the render-side monitor held for at most log2(Capacity) probes.
            int low = 0, high = _count - 1;
            while (low < high)
            {
                int mid = low + (high - low + 1) / 2;
                if (_entries[(oldest + mid) % Capacity].Frame <= target) low = mid;
                else high = mid - 1;
            }
            return _entries[(oldest + low) % Capacity].Snapshot;
        }
    }
}

