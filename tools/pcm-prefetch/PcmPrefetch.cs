namespace Laveyana.LavPulse.Research;

internal enum PrefetchStatus { Data, Starved, Ended, Faulted, Stopped }

internal readonly record struct PrefetchRead(int Frames, long SourcePosition, PrefetchStatus Status);

// One worker owns the input and writes the ring. One render owner reads the
// ring. Any number of control callers can publish a newer seek request.
internal sealed class PcmPrefetch : IAsyncDisposable
{
    public const int FrameBytes = 4; // interleaved stereo PCM16
    private sealed class Request(long frame)
    {
        public long Frame { get; } = frame;
        public IOException? Fault;
    }

    private struct Slot
    {
        public Request Request;
        public int Frames;
    }

    private readonly long _length;
    private readonly int _slotFrames;
    private readonly byte[] _pcm;
    private readonly Slot[] _slots;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private Request _requested = new(0);
    private Request? _reading;
    private long _readSequence, _writeSequence, _position;
    private int _offset, _closing;
    private long _starvedBlocks, _discardedSlots, _obsoleteReads;

    public PcmPrefetch(Stream input, long length, int slotFrames, int slots)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, long.MaxValue / FrameBytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(slotFrames, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slotFrames, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slots, 256);
        if (!input.CanRead || !input.CanSeek) throw new ArgumentException("A readable, seekable PCM stream is required.", nameof(input));

        _length = length;
        _slotFrames = slotFrames;
        _slots = new Slot[slots];
        _pcm = new byte[slots * slotFrames * FrameBytes];
        _worker = Task.Run(() => FillAsync(input, _stop.Token));
    }

    public int BufferedSlots => (int)Math.Clamp(
        Volatile.Read(ref _writeSequence) - Volatile.Read(ref _readSequence), 0, _slots.Length);
    public long StarvedBlocks => Volatile.Read(ref _starvedBlocks);
    public long DiscardedSlots => Volatile.Read(ref _discardedSlots);
    public long ObsoleteReads => Volatile.Read(ref _obsoleteReads);
    public IOException? Fault => Volatile.Read(ref Volatile.Read(ref _requested).Fault);

    // The latest command at the start of Read wins. Output submitted before
    // that boundary remains the device's responsibility.
    public void Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing) != 0, this);
        Interlocked.Exchange(ref _requested, new Request(Math.Clamp(frame, 0, _length)));
    }

    public PrefetchRead Read(Span<byte> destination)
    {
        if (destination.Length % FrameBytes != 0)
            throw new ArgumentException("Incomplete PCM frame.", nameof(destination));

        if (Volatile.Read(ref _closing) != 0)
        {
            destination.Clear();
            return new(0, _position, PrefetchStatus.Stopped);
        }

        var request = Volatile.Read(ref _requested);
        if (!ReferenceEquals(_reading, request))
        {
            _reading = request;
            _position = request.Frame;
        }

        long head = _readSequence;
        long tail = Volatile.Read(ref _writeSequence);
        int written = 0;
        while (head < tail && written < destination.Length)
        {
            int index = (int)(head % _slots.Length);
            var slot = _slots[index];
            if (ReferenceEquals(slot.Request, request))
            {
                int count = Math.Min(slot.Frames - _offset, (destination.Length - written) / FrameBytes);
                int bytes = count * FrameBytes;
                _pcm.AsSpan((index * _slotFrames + _offset) * FrameBytes, bytes).CopyTo(destination[written..]);
                written += bytes;
                _position += count;
                _offset += count;
                if (_offset < slot.Frames) break;
            }
            else
            {
                _discardedSlots++;
            }
            _offset = 0;
            // Publish after the last access to this slot. The producer cannot
            // overwrite its header or payload before observing this advance.
            Volatile.Write(ref _readSequence, ++head);
        }

        var status = PrefetchStatus.Data;
        if (written < destination.Length)
        {
            destination[written..].Clear();
            if (_position >= _length) status = PrefetchStatus.Ended;
            else if (Volatile.Read(ref request.Fault) is not null) status = PrefetchStatus.Faulted;
            else
            {
                _starvedBlocks++;
                status = PrefetchStatus.Starved;
            }
        }
        return new(written / FrameBytes, _position, status);
    }

    private async Task FillAsync(Stream input, CancellationToken token)
    {
        await using (input.ConfigureAwait(false))
        using (var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(4)))
        {
            long tail = 0;
            long frame = 0;
            Request? active = null;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var request = Volatile.Read(ref _requested);
                    if (!ReferenceEquals(active, request))
                    {
                        active = request;
                        frame = request.Frame;
                    }
                    if (frame >= _length || active.Fault is not null ||
                        tail - Volatile.Read(ref _readSequence) == _slots.Length)
                    {
                        await timer.WaitForNextTickAsync(token).ConfigureAwait(false);
                        continue;
                    }

                    int index = (int)(tail % _slots.Length);
                    int frames = (int)Math.Min(_slotFrames, _length - frame);
                    try
                    {
                        long byteOffset = frame * FrameBytes;
                        if (input.Position != byteOffset) input.Position = byteOffset;
                        await input.ReadExactlyAsync(_pcm.AsMemory(index * _slotFrames * FrameBytes, frames * FrameBytes),
                            token).ConfigureAwait(false);
                    }
                    catch (IOException error)
                    {
                        Volatile.Write(ref active.Fault, error);
                        continue;
                    }

                    if (!ReferenceEquals(active, Volatile.Read(ref _requested)))
                    {
                        _obsoleteReads++;
                        continue;
                    }
                    _slots[index] = new Slot { Request = active, Frames = frames };
                    frame += frames;
                    Volatile.Write(ref _writeSequence, ++tail);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // The worker owns the stream until pending I/O has finished.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        bool owner = Interlocked.Exchange(ref _closing, 1) == 0;
        if (owner) _stop.Cancel();
        try { await _worker.ConfigureAwait(false); }
        finally { if (owner) _stop.Dispose(); }
    }
}
