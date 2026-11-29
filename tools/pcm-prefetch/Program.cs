using System.Buffers.Binary;
using Laveyana.LavPulse.Research;

if (args.Length > 0 && args[0] == "--bench")
{
    await PrefetchBenchmark.RunAsync(args);
    return;
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var token = timeout.Token;

var delayed = new GatedInput(CreatePcm(2048));
await using (var source = new PcmPrefetch(delayed, 2048, 64, 4))
{
    await delayed.Entered.Task.WaitAsync(token);
    source.Seek(222);
    source.Seek(1000);
    byte[] oneFrame = new byte[PcmPrefetch.FrameBytes];
    Array.Fill(oneFrame, (byte)0xFF);
    var starved = source.Read(oneFrame);
    Require(starved == new PrefetchRead(0, 1000, PrefetchStatus.Starved) &&
        BinaryPrimitives.ReadInt32LittleEndian(oneFrame) == 0, "An unfinished older seek reached the reader.");

    delayed.Release.TrySetResult();
    await WaitAsync(() => source.BufferedSlots == 4, token);
    int read = source.Read(oneFrame).Frames;
    Require(read == 1 && BinaryPrimitives.ReadInt32LittleEndian(oneFrame) == 1001 &&
        source.ObsoleteReads == 1, "The late completion was not dropped.");

    Parallel.For(0, 32, i => source.Seek(i * 23));
    source.Seek(1500);
    var empty = source.Read(oneFrame);
    // If the producer already ran, only fresh frames can be returned.
    Require(empty.Frames == 0 || BinaryPrimitives.ReadInt32LittleEndian(oneFrame) == 1501,
        "Partially consumed stale PCM escaped a seek.");
    Require(source.DiscardedSlots > 0, "The reader did not discard obsolete slots.");
    await WaitAsync(() => source.BufferedSlots == 4, token);
    if (empty.Frames == 0)
        Require(source.Read(oneFrame).Frames == 1 && BinaryPrimitives.ReadInt32LittleEndian(oneFrame) == 1501,
            "The final seek did not win.");
}

const int inputFrames = 1025;
byte[] pcm = CreatePcm(inputFrames);
await using (var source = new PcmPrefetch(new MemoryStream(pcm), inputFrames, 16, 70))
{
    await WaitAsync(() => source.BufferedSlots == 65, token);
    byte[] result = new byte[pcm.Length + PcmPrefetch.FrameBytes * 2];
    int offset = 0;
    while (offset < pcm.Length)
    {
        var slice = result.AsSpan(offset, Math.Min(23 * PcmPrefetch.FrameBytes, result.Length - offset));
        var read = source.Read(slice);
        Require(read.Status is PrefetchStatus.Data or PrefetchStatus.Ended && read.Frames > 0,
            "A preloaded stream starved or ended early.");
        offset += read.Frames * PcmPrefetch.FrameBytes;
    }
    Require(result.AsSpan(0, pcm.Length).SequenceEqual(pcm), "Frame order changed across ring slots.");
    Require(source.Read(result.AsSpan(pcm.Length)).Status == PrefetchStatus.Ended && source.StarvedBlocks == 0,
        "EOF was counted as an underrun.");
}

var failing = new RetryInput(pcm);
await using (var source = new PcmPrefetch(failing, inputFrames, 16, 4))
{
    await WaitAsync(() => source.Fault is not null, token);
    byte[] frame = new byte[PcmPrefetch.FrameBytes];
    Require(source.Read(frame).Status == PrefetchStatus.Faulted, "Read fault was mistaken for EOF.");
    source.Seek(50);
    await WaitAsync(() => source.BufferedSlots > 0, token);
    Require(source.Read(frame).Frames == 1 && BinaryPrimitives.ReadInt32LittleEndian(frame) == 51,
        "Could not recover after a new seek.");
}

var pending = new GatedInput(pcm);
var stopping = new PcmPrefetch(pending, inputFrames, 16, 4);
await pending.Entered.Task.WaitAsync(token);
await Task.WhenAll(stopping.DisposeAsync().AsTask(), stopping.DisposeAsync().AsTask()).WaitAsync(token);
Require(pending.Disposed && stopping.Read(new byte[4]).Status == PrefetchStatus.Stopped,
    "Shutdown did not complete the read before disposing its stream.");
Console.WriteLine("OK: seek generations, stale completion, partial slots, EOF, retry and cancellation.");

static byte[] CreatePcm(int frames)
{
    var data = new byte[frames * PcmPrefetch.FrameBytes];
    for (int frame = 0; frame < frames; frame++)
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(frame * PcmPrefetch.FrameBytes), frame + 1);
    return data;
}

static async Task WaitAsync(Func<bool> ready, CancellationToken token)
{
    while (!ready()) await Task.Delay(1, token);
}

static void Require(bool check, string message)
{
    if (!check) throw new InvalidOperationException(message);
}

sealed class GatedInput(byte[] bytes) : MemoryStream(bytes)
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Disposed { get; private set; }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Entered.TrySetResult()) await Release.Task.WaitAsync(cancellationToken);
        return base.Read(buffer.Span);
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

sealed class RetryInput(byte[] bytes) : MemoryStream(bytes)
{
    private bool _failed;

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_failed) return base.ReadAsync(buffer, cancellationToken);
        _failed = true;
        return ValueTask.FromException<int>(new IOException("Injected source failure."));
    }
}
