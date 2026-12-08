namespace Laveyana.Audio.Playback;

/// <summary>Independent of diagnostic histograms; no locks or allocations in rendering.</summary>
internal sealed class PlaybackPressureCounter
{
    private int _enabled;
    private long _late;
    internal bool Enabled
    {
        get => Volatile.Read(ref _enabled) != 0;
        set => Volatile.Write(ref _enabled, value ? 1 : 0);
    }
    internal long LateBlocks => Interlocked.Read(ref _late);

    internal void Record(long elapsedTicks, int requestedFrames)
    {
        if (requestedFrames > 0 && elapsedTicks >
            System.Diagnostics.Stopwatch.Frequency * (long)requestedFrames / PlaybackFormat.SampleRate)
            Interlocked.Increment(ref _late);
    }
}
