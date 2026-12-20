using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Caching;

/// <summary>Canonical PCM file reader with a single render owner and optional asynchronous prefetch.</summary>
public interface IPcmCacheReader : IPcmSource, IDisposable
{
    long Length { get; }
    long Position { get; }
    int LastReadFrames { get; }
    bool Starved { get; }
    void Seek(long frame);
    long RemainingAtRate(double rate);
    bool ReadyFor(int frames, double rate);
    int ReadAtRate(Span<float> destination, double rate);
}

/// <summary>Reusable raw PCM16 file access and pass-through recording.</summary>
public static class PcmCache
{
    /// <summary>Open a cache containing the specified number of stereo frames. The reader owns the file handle.</summary>
    public static IPcmCacheReader Open(string path, long length, long start = 0, bool prefetch = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, long.MaxValue / CanonicalPcmFormat.Pcm16FrameBytes);
        return new CachedPcmSource(path, new DeckCursor(length, start), prefetch);
    }

    /// <summary>Write a PCM16 copy of every block read, without changing its float samples.
    /// The caller retains ownership of both the source and the destination stream.</summary>
    public static IPcmSource Record(IPcmSource source, Stream output)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        if (source.SampleRate != CanonicalPcmFormat.SampleRate)
            throw new ArgumentException("Cache recording requires the canonical PCM sample rate.", nameof(source));
        if (!output.CanWrite) throw new ArgumentException("The PCM destination must be writable.", nameof(output));
        return new RecordingPcmSource(source, output);
    }
}
