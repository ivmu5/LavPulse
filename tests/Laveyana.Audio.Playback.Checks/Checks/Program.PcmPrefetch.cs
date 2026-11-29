using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static async Task CheckProductionPrefetch(string directory, CachedTrack first, CachedTrack second)
    {
        const int page = PcmReadAhead.PageFrames;
        const int length = 18 * page;
        var bytes = new byte[length * PlaybackFormat.Pcm16FrameBytes];
        for (int i = 0; i < length; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), i + 1);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var gated = new GatedPcmStream(bytes);
        var loader = new PcmReadAhead(gated, length, 0);
        try
        {
            await gated.Entered.Task.WaitAsync(token);
            loader.Reposition(12 * page + 7);
            loader.Reposition(12 * page + 19);
            var wanted = new byte[1024 * 4];
            Require(!loader.TryCopy(12 * page + 19, wanted), "Stale data was readable during an outstanding seek.");
            gated.Release.Set();
            await WaitForPrefetch(() => loader.TryCopy(12 * page + 19, wanted), token);
            Require(wanted.AsSpan().SequenceEqual(bytes.AsSpan((12 * page + 19) * 4, wanted.Length)),
                "The loader returned the wrong generation or corrupted a page boundary.");
            loader.Reposition(3 * page - 4);
            await WaitForPrefetch(() => loader.TryCopy(3 * page - 4, wanted), token);
            Require(wanted.AsSpan().SequenceEqual(bytes.AsSpan((3 * page - 4) * 4, wanted.Length)),
                "A full old cache blocked a new generation while no read consumed it.");
        }
        finally
        {
            loader.Dispose();
            gated.Release.Set();
            await loader.Completion.WaitAsync(token);
        }
        Require(gated.Closed, "The prefetch worker did not close its own stream.");

        await CheckPrefetchStaleLease(bytes, length, token);

        var failedWorker = new PcmReadAhead(new ObservedPcmStream(bytes,
            _ => throw new InvalidOperationException("Failed file worker.")), length, 0);
        try
        {
            try { await failedWorker.Completion.WaitAsync(token); }
            catch (InvalidOperationException error) when (error.Message == "Failed file worker.") { }
            bool reported = false;
            try { _ = failedWorker.HasFrames(0, 1); }
            catch (IOException error) { reported = error.InnerException is InvalidOperationException; }
            Require(reported, "An unexpectedly stopped worker was treated as transient starvation.");
        }
        finally { failedWorker.Dispose(); }

        var shortFile = new PcmReadAhead(new MemoryStream(new byte[4]), 2, 0);
        try
        {
            while (true)
            {
                try { Require(!shortFile.HasFrames(0, 2), "A truncated page was published."); }
                catch (IOException error)
                {
                    Require(error.InnerException is EndOfStreamException, "A corrupt cache was treated as a normal EOF.");
                    break;
                }
                await Task.Delay(1, token);
            }
        }
        finally
        {
            shortFile.Dispose();
            await shortFile.Completion.WaitAsync(token);
        }

        string file = Path.Combine(directory, "prefetch-parity.pcm");
        await File.WriteAllBytesAsync(file, bytes, token);
        using var sync = new CachedPcmSource(file, new DeckCursor(length, 0));
        using var asyncRead = new CachedPcmSource(file, new DeckCursor(length, 0), prefetch: true);
        var control = new float[2048];
        var experimental = new float[2048];
        foreach (int target in new[] { 0, 3 * page - 3, 12 * page + 117, length - 5, length })
        {
            sync.Reposition(target);
            asyncRead.Reposition(target);
            foreach (double speed in new[] { 1d, 1.25, .75 })
            {
                await WaitForPrefetch(() => asyncRead.ReadyFor(1024, speed), token);
                int expected = sync.ReadAtRate(control, speed);
                int frames = asyncRead.ReadAtRate(experimental, speed);
                Require(frames == expected && !asyncRead.Starved && MemoryMarshal.AsBytes(control.AsSpan(0, frames * 2))
                    .SequenceEqual(MemoryMarshal.AsBytes(experimental.AsSpan(0, frames * 2))),
                    "PCM differs across the same speed, offset, and EOF in the prefetch path.");
            }
        }

        await CompareBufferedQueue(first, second, token);
        Console.WriteLine("OK: production prefetch generations, bounded pages, seek, EOF, errors, PCM speed parity and crossfade.");
    }

    private static async Task CompareBufferedQueue(CachedTrack first, CachedTrack second, CancellationToken token)
    {
        using var sync = new QueueSource();
        using var prefetch = new QueueSource(pcmPrefetch: true);
        foreach (var queue in new[] { sync, prefetch })
        {
            queue.SetFirst(first);
            queue.SetAutoMix(false);
            queue.SetCrossfadeDuration(90);
            Require(queue.SetNext(second), "Failed to prepare both voices.");
        }

        var expected = new float[2048];
        var received = new float[2048];
        // Let the two independent sources run until the first real block. It
        // may carry a recovery gain if the file worker has just started.
        await WaitForPrefetch(() =>
        {
            long before = prefetch.PrefetchStatistics.SourceFrames;
            Require(prefetch.Read(received) == 1024, "Prefetch starvation reached the output as EOF.");
            return prefetch.PrefetchStatistics.SourceFrames > before;
        }, token);
        sync.Read(expected);
        Require(sync.Snapshot.Current == prefetch.Snapshot.Current, "A substituted block advanced the source cursor.");
        Require(sync.RequestMix() && prefetch.RequestMix(), "Cannot schedule a two-voice parity transition.");

        using var a = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var b = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        // A paced comparison leaves ample time for a deliberately unpinned
        // worker. Retrying a full starvation block never advances either voice.
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(15, token);
            int expectedCount = sync.Read(expected);
            int receivedCount = prefetch.Read(received);
            Require(receivedCount == expectedCount && sync.Snapshot == prefetch.Snapshot,
                "Buffered crossfade changed the deck positions or duration.");
            a.AppendData(MemoryMarshal.AsBytes(expected.AsSpan(0, expectedCount * 2)));
            b.AppendData(MemoryMarshal.AsBytes(received.AsSpan(0, receivedCount * 2)));
        }
        Require(a.GetHashAndReset().AsSpan().SequenceEqual(b.GetHashAndReset()), "Crossfade changed the PCM stream.");
    }

    private static async Task WaitForPrefetch(Func<bool> ready, CancellationToken token)
    {
        while (!ready()) await Task.Delay(1, token);
    }

    private static async Task CheckPrefetchStaleLease(byte[] bytes, int length, CancellationToken token)
    {
        const int oldBlock = PcmReadAhead.PageFrames;
        const int target = 6 * PcmReadAhead.PageFrames;
        using var finishOld = new ManualResetEventSlim();
        using var finishLease = new ManualResetEventSlim();
        var oldStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleLease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerSkippedTarget = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var targetStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = new ObservedPcmStream(bytes, frame =>
        {
            if (frame == oldBlock)
            {
                oldStarted.TrySetResult();
                finishOld.Wait(token);
            }
            else if (frame == target + PcmReadAhead.PageFrames) workerSkippedTarget.TrySetResult();
            else if (frame == target) targetStarted.TrySetResult();
        });
        var loader = new PcmReadAhead(stream, length, 0, () =>
        {
            staleLease.TrySetResult();
            finishLease.Wait(token);
        });
        Task<bool>? reader = null;
        try
        {
            await oldStarted.Task.WaitAsync(token);
            loader.Reposition(target);
            reader = Task.Run(() => loader.HasFrames(target, 1), token);
            await staleLease.Task.WaitAsync(token);
            finishOld.Set();
            await workerSkippedTarget.Task.WaitAsync(token);
            Require(!targetStarted.Task.IsCompleted, "Worker overwrote a page while it was leased.");
            finishLease.Set();
            Require(!await reader.WaitAsync(token), "The stale lease returned frames from the wrong generation.");
            // Do not issue a second read or advance the cursor to rescue the worker.
            await targetStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            await WaitForPrefetch(() => loader.HasFrames(target, 1), token);
        }
        finally
        {
            finishOld.Set();
            finishLease.Set();
            if (reader is not null) await reader.WaitAsync(token);
            loader.Dispose();
            await loader.Completion.WaitAsync(token);
        }
    }

    private sealed class ObservedPcmStream(byte[] bytes, Action<long> beforeRead) : MemoryStream(bytes)
    {
        public override int Read(Span<byte> buffer)
        {
            beforeRead(Position / PlaybackFormat.Pcm16FrameBytes);
            return base.Read(buffer);
        }
    }

    private sealed class GatedPcmStream(byte[] bytes) : MemoryStream(bytes)
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim Release = new(false);
        public bool Closed { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            if (Entered.TrySetResult()) Release.Wait();
            return base.Read(buffer);
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }
}
