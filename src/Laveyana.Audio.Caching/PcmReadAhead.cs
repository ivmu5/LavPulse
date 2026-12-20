namespace Laveyana.Audio.Playback;

/// <summary>A bounded PCM page cache with one file worker and one render reader.</summary>
internal sealed class PcmReadAhead : IDisposable
{
    internal const int PageFrames = CanonicalPcmFormat.BlockFrames;
    private const int PageCount = 6; // 128 ms at 48 kHz.
    private const int FrameBytes = CanonicalPcmFormat.Pcm16FrameBytes;
    private const int Free = 0, Ready = 1, Reading = 2, Writing = 3;

    private sealed class Page
    {
        public readonly byte[] Bytes = new byte[PageFrames * FrameBytes];
        public int State;
        public long Version, Number;
    }

    private sealed record ReadFailure(long Version, IOException Error);

    private readonly Page[] _pages = Enumerable.Range(0, PageCount).Select(_ => new Page()).ToArray();
    private readonly AutoResetEvent _wake = new(false);
    private readonly long _length;
    private readonly Action? _beforeStaleLeaseRelease;
    private long _version, _requiredFrame;
    private int _stopping;
    private ReadFailure? _fault;

    public PcmReadAhead(Stream input, long length, long frame, Action? beforeStaleLeaseRelease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, long.MaxValue / FrameBytes);
        _length = length;
        _beforeStaleLeaseRelease = beforeStaleLeaseRelease;
        _requiredFrame = frame;
        Completion = Task.Factory.StartNew(() => Load(input), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    // Only the render owner changes transport. An odd revision denotes an in-progress seek.
    public void Reposition(long frame)
    {
        Interlocked.Increment(ref _version);
        Volatile.Write(ref _requiredFrame, frame);
        Interlocked.Increment(ref _version);
        _wake.Set();
    }

    public void Advance(long frame)
    {
        long prior = _requiredFrame;
        Volatile.Write(ref _requiredFrame, frame);
        if (prior / PageFrames != frame / PageFrames)
            _wake.Set();
    }

    public Task Completion { get; }

    public bool HasFrames(long frame, int frames) => Access(frame, frames, default, copy: false);
    public bool TryCopy(long frame, Span<byte> bytes) => Access(frame, bytes.Length / FrameBytes, bytes, copy: true);

    private bool Access(long frame, int frames, Span<byte> destination, bool copy)
    {
        long version = Volatile.Read(ref _version);
        while (frames != 0)
        {
            long number = frame / PageFrames;
            int start = (int)(frame % PageFrames);
            int count = Math.Min(PageFrames - start, frames);
            var page = _pages[(int)(number % PageCount)];
            bool matched = false;
            if (Interlocked.CompareExchange(ref page.State, Reading, Ready) == Ready)
            {
                matched = page.Version == version && page.Number == number;
                try
                {
                    if (!matched) _beforeStaleLeaseRelease?.Invoke();
                    else if (copy) page.Bytes.AsSpan(start * FrameBytes, count * FrameBytes).CopyTo(destination);
                }
                finally
                {
                    Volatile.Write(ref page.State, Ready);
                    // A seek can leave an old page in the requested slot. The
                    // worker may have skipped it while we held the read lease.
                    if (!matched) _wake.Set();
                }
            }

            if (!matched)
            {
                if (Volatile.Read(ref _fault) is { } error && error.Version == version)
                    throw new IOException("Unable to read the PCM cache asynchronously.", error.Error);
                if (Completion.IsFaulted)
                    throw new IOException("The PCM cache worker stopped unexpectedly.", Completion.Exception!.GetBaseException());
                return false;
            }
            if (copy) destination = destination[(count * FrameBytes)..];
            frame += count;
            frames -= count;
        }
        return true;
    }

    private void Load(Stream input)
    {
        using (input)
        {
            while (Volatile.Read(ref _stopping) == 0)
            {
                long version = Volatile.Read(ref _version);
                long frame = Volatile.Read(ref _requiredFrame);
                if ((version & 1) != 0 || version != Volatile.Read(ref _version))
                {
                    _wake.WaitOne();
                    continue;
                }

                long first = frame / PageFrames;
                for (long number = first; number < first + PageCount; number++)
                {
                    long start = number * PageFrames;
                    if (start >= _length || version != Volatile.Read(ref _version) ||
                        Volatile.Read(ref _stopping) != 0 || _fault?.Version == version)
                        break;
                    var page = _pages[(int)(number % PageCount)];
                    int prior = Volatile.Read(ref page.State);
                    if (prior == Ready && page.Version == version && page.Number == number) continue;
                    // The worker may only overwrite complete, unleased pages.
                    if (prior is not (Free or Ready) ||
                        Interlocked.CompareExchange(ref page.State, Writing, prior) != prior)
                        continue;
                    bool complete = false;
                    try
                    {
                        long offset = checked(start * FrameBytes);
                        if (input.Position != offset) input.Position = offset;
                        int frames = (int)Math.Min(PageFrames, _length - start);
                        input.ReadExactly(page.Bytes.AsSpan(0, frames * FrameBytes));
                        if (version == Volatile.Read(ref _version))
                        {
                            page.Version = version;
                            page.Number = number;
                            complete = true;
                        }
                    }
                    catch (IOException error)
                    {
                        Volatile.Write(ref _fault, new ReadFailure(version, error));
                    }
                    finally { Volatile.Write(ref page.State, complete ? Ready : Free); }
                }
                if (Volatile.Read(ref _stopping) == 0) _wake.WaitOne();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
        _wake.Set();
        // File and wait-handle lifetimes extend through any outstanding read.
        _ = Completion.ContinueWith(static (worker, state) =>
        {
            if (worker.IsFaulted) _ = worker.Exception;
            ((AutoResetEvent)state!).Dispose();
        }, _wake,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
