using System.Diagnostics;

namespace Laveyana.Audio.Playback.Telemetry;

public readonly record struct RenderInterval(long Index, RenderTiming Timing);

// Audio never waits for a snapshot. One writer owns the slot until its
// even stamp is published. A concurrent writer is counted and skipped.
public sealed class PlaybackRenderTimeline
{
    public const int Capacity = 120;
    private readonly Slot[] _slots;
    private readonly long _origin, _period;
    private long _latest = -1, _skipped;
    private int _writing;

    public PlaybackRenderTimeline(long origin, int seconds, int sampleRate = CanonicalPcmFormat.SampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(origin);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seconds, 60);
        SampleRate = sampleRate;
        _slots = Enumerable.Range(0, Capacity).Select(_ => new Slot(sampleRate)).ToArray();
        _origin = origin;
        _period = seconds * Stopwatch.Frequency;
    }

    public int SampleRate { get; }

    public long Skipped => Interlocked.Read(ref _skipped);

    public void Record(long completedAt, long elapsedTicks, int frames)
    {
        if (completedAt < _origin || elapsedTicks < 0 || frames <= 0) return;
        long index = (completedAt - _origin) / _period;
        if (Interlocked.CompareExchange(ref _writing, 1, 0) != 0)
        {
            Interlocked.Increment(ref _skipped);
            return;
        }
        try
        {
            if (index < _latest)
            {
                Interlocked.Increment(ref _skipped);
                return;
            }
            var slot = _slots[(int)(index % Capacity)];
            long version = Interlocked.Increment(ref slot.Stamp);
            if (slot.Index != index)
            {
                slot.Metrics.Clear();
                Volatile.Write(ref slot.Index, index);
            }
            slot.Metrics.Record(elapsedTicks, frames);
            Volatile.Write(ref slot.Stamp, version + 1);
            Volatile.Write(ref _latest, index);
        }
        finally { Volatile.Write(ref _writing, 0); }
    }

    public RenderInterval[] Snapshot(long now)
    {
        if (now < _origin) return [];
        long latest = (now - _origin) / _period;
        long earliest = Math.Max(0, latest - Capacity + 1);
        var result = new List<RenderInterval>(_slots.Length);
        foreach (var slot in _slots)
        {
            for (int retry = 0; retry < 3; retry++)
            {
                long stamp = Volatile.Read(ref slot.Stamp);
                if ((stamp & 1) != 0) continue;
                long index = Volatile.Read(ref slot.Index);
                if (index < earliest || index > latest) break;
                var timing = slot.Metrics.Snapshot();
                Thread.MemoryBarrier();
                if (stamp != Volatile.Read(ref slot.Stamp)) continue;
                result.Add(new(index, timing));
                break;
            }
        }
        result.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        return result.ToArray();
    }

    private sealed class Slot(int sampleRate)
    {
        public readonly PlaybackRenderMetrics Metrics = new(sampleRate);
        public long Stamp, Index = -1;
    }
}
