namespace Laveyana.Audio.Playback.Telemetry;

/// <summary>Independent of diagnostic histograms; no locks or allocations in rendering.</summary>
public sealed class PlaybackPressureCounter
{
    private int _enabled;
    private long _late;

    public PlaybackPressureCounter(int sampleRate = CanonicalPcmFormat.SampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        SampleRate = sampleRate;
    }

    public int SampleRate { get; }

    /// <summary>Allows the caller to skip measuring render durations when pressure feedback is unused.</summary>
    public bool Enabled
    {
        get => Volatile.Read(ref _enabled) != 0;
        set => Volatile.Write(ref _enabled, value ? 1 : 0);
    }
    public long LateBlocks => Interlocked.Read(ref _late);

    public void Record(long elapsedTicks, int requestedFrames)
    {
        if (requestedFrames > 0 && elapsedTicks >
            System.Diagnostics.Stopwatch.Frequency * (long)requestedFrames / SampleRate)
            Interlocked.Increment(ref _late);
    }
}
