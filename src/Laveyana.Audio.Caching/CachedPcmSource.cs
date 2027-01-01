using System.Runtime.InteropServices;
using Laveyana.Audio.Caching;

namespace Laveyana.Audio.Playback;

internal sealed class CachedPcmSource : IPcmCacheReader
{
    private const int FileWindowBytes = 32 * 1024;
    private readonly DeckCursor _cursor;
    private readonly FileStream? _file;
    private readonly PcmReadAhead? _readAhead;
    private readonly byte[]? _fileWindow;
    private long _windowOffset = -1;
    private int _windowBytes;
    private readonly short[] _buffer = new short[(CanonicalPcmFormat.BlockFrames * 5 / 4 + 2) * PcmMixer.ChannelCount];
    private DeckCursor.SeekPoint? _applied;
    private long _position;
    private double _fraction;
    private bool _disposed;

    public CachedPcmSource(string path, DeckCursor cursor, bool prefetch = false)
    {
        _cursor = cursor;
        // FileStream's managed buffer is lazy. Give the synchronous path an
        // equivalent window during preparation so the first render does not allocate it.
        if (!prefetch) _fileWindow = new byte[FileWindowBytes];
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
        if (!prefetch) _file = file;
        else _readAhead = StartPrefetch(file);
    }

    // Internal stream boundary for deterministic read-ahead fault/latency checks.
    // The same worker and ownership rules apply as for the normal file cache.
    internal CachedPcmSource(Stream input, DeckCursor cursor)
    {
        _cursor = cursor;
        _readAhead = StartPrefetch(input);
    }

    private PcmReadAhead StartPrefetch(Stream input)
    {
        try
        {
            _applied = _cursor.Pending;
            _position = _applied.Frame;
            return new PcmReadAhead(input, _cursor.Length, _position);
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    public int SampleRate => CanonicalPcmFormat.SampleRate;
    public int LastReadFrames { get; private set; }
    public bool Starved { get; private set; }
    public long Length => _cursor.Length;
    public long Position => _cursor.Position;

    public void Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cursor.Seek(frame);
    }

    bool IPcmCacheReader.ReadyFor(int frames, double rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, CanonicalPcmFormat.BlockFrames);
        // Validate even for the synchronous reader, whose internal readiness
        // shortcut deliberately avoids work in the existing queue path.
        _ = RemainingAtRate(rate);
        return ReadyFor(frames, rate);
    }

    internal bool ReadyFor(int frames, double rate)
    {
        if (_readAhead is null) return true;
        int output = (int)Math.Min(frames, RemainingAtRate(rate));
        return output == 0 || _readAhead.HasFrames(_position, RequiredFrames(output, rate));
    }

    private int RequiredFrames(int frames, double rate) => rate == 1 && _fraction == 0 ? frames :
        (int)Math.Min(_cursor.Length - _position, (long)(_fraction + (frames - 1) * rate) + 2);

    /// <summary>Returns the number of output frames remaining at the chosen speed.</summary>
    public long RemainingAtRate(double rate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(rate) || rate < .75 || rate > 1.25)
            throw new ArgumentOutOfRangeException(nameof(rate));
        ApplyPendingSeek();
        return (long)Math.Ceiling((_cursor.Length - _position - _fraction) / rate);
    }

    /// <summary>Reads the PCM cache at its original rate.</summary>
    public int Read(Span<float> destination) =>
        ReadAtRate(destination, 1);

    // Used by the queue's render owner, which is also the sole writer of
    // its private deck cursor. Standalone decks keep the pending-seek API.
    internal void Reposition(long frame)
    {
        _applied = _cursor.Pending;
        _position = frame;
        _fraction = 0;
        _readAhead?.Reposition(frame);
        _cursor.Report(frame, _applied);
    }

    /// <summary>Reads stereo samples at the requested speed, keeping the cursor in source frames.</summary>
    public int ReadAtRate(Span<float> destination, double rate)
    {
        LastReadFrames = 0;
        Starved = false;
        const int channels = CanonicalPcmFormat.Channels;
        if (destination.Length % channels != 0)
            throw new ArgumentException("Cache reads require complete stereo frames.", nameof(destination));
        int frames = (int)Math.Min(Math.Min(destination.Length / channels, CanonicalPcmFormat.BlockFrames), RemainingAtRate(rate));
        if (frames == 0)
        {
            LastReadFrames = 0;
            _cursor.Report(_position, _applied);
            return 0;
        }

        bool direct = rate == 1 && _fraction == 0;
        int inputFrames = RequiredFrames(frames, rate);
        var samples = _buffer.AsSpan(0, inputFrames * channels);
        var bytes = MemoryMarshal.AsBytes(samples);
        if (_file is { } file)
        {
            long byteOffset = checked(_position * CanonicalPcmFormat.Pcm16FrameBytes);
            ReadFile(file, byteOffset, bytes);
        }
        else if (!_readAhead!.TryCopy(_position, bytes))
        {
            Starved = true;
            return 0;
        }
        if (direct)
        {
            Pcm16.Decode(samples, destination);
        }
        else
        {
            for (int frame = 0; frame < frames; frame++)
            {
                double sourceFrame = _fraction + frame * rate;
                int index = (int)sourceFrame;
                float weight = (float)(sourceFrame - index);
                int next = Math.Min(index + 1, inputFrames - 1) * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    int first = samples[index * channels + channel];
                    int last = samples[next + channel];
                    destination[frame * channels + channel] = (first + (last - first) * weight) / 32768f;
                }
            }
        }

        double advanced = _fraction + frames * rate;
        _position = Math.Min(_cursor.Length, _position + (long)advanced);
        _fraction = _position == _cursor.Length ? 0 : advanced - (long)advanced;
        _readAhead?.Advance(_position);
        LastReadFrames = frames;
        _cursor.Report(_position, _applied);
        return frames;
    }

    private void ReadFile(FileStream file, long offset, Span<byte> destination)
    {
        var window = _fileWindow!;
        while (!destination.IsEmpty)
        {
            long start = offset - _windowOffset;
            if (_windowOffset < 0 || (ulong)start >= (ulong)_windowBytes)
            {
                _windowOffset = -1;
                if (file.Position != offset) file.Position = offset;
                _windowBytes = file.Read(window);
                if (_windowBytes == 0) throw new EndOfStreamException("The PCM cache ended inside a requested block.");
                _windowOffset = offset;
                start = 0;
            }
            int count = Math.Min(destination.Length, _windowBytes - (int)start);
            window.AsSpan((int)start, count).CopyTo(destination);
            destination = destination[count..];
            offset += count;
        }
    }

    private void ApplyPendingSeek()
    {
        var pending = _cursor.Pending;
        if (pending != _applied)
        {
            _position = pending.Frame;
            _fraction = 0;
            _applied = pending;
            _readAhead?.Reposition(_position);
        }
    }

    /// <summary>Releases the underlying cache file after output stops.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LastReadFrames = 0;
        _file?.Dispose();
        _readAhead?.Dispose();
    }
}
