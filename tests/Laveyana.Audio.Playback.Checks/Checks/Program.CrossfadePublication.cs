using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static async Task CheckCrossfadePublication(CachedTrack first, CachedTrack second)
    {
        using var queue = new QueueSource();
        queue.SetAutoMix(false);
        queue.SetFirst(first);
        Require(queue.SetNext(second), "Could not prepare the incoming crossfade source.");
        var block = new float[128];
        queue.Read(block);
        long offset = queue.Snapshot.Current!.Value.Position;
        Require(queue.RequestMix(), "Could not start the crossfade publication test.");
        long initial = GC.GetAllocatedBytesForCurrentThread();
        queue.Read(block);
        long entryBytes = GC.GetAllocatedBytesForCurrentThread() - initial;
        Require(entryBytes < 4096, $"The first incoming block allocated {entryBytes} bytes on the render thread.");

        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 32; i++) queue.Read(block);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Require(allocated == 0, $"Active crossfade allocated {allocated} bytes for 32 steady blocks.");

        using var finished = new CancellationTokenSource();
        using var observing = new ManualResetEventSlim();
        var reader = Task.Run(() =>
        {
            int reads = 0;
            long previous = 0;
            do
            {
                var snapshot = queue.Snapshot;
                Require(snapshot.Incoming is { } incoming && snapshot.Current is { } current &&
                    current.Position - incoming.Position == offset && incoming.Position >= previous,
                    "Crossfade publication combined two different render blocks or moved backwards.");
                previous = snapshot.Incoming!.Value.Position;
                reads++;
                observing.Set();
            } while (!finished.IsCancellationRequested);
            return reads;
        });
        try
        {
            Require(observing.Wait(TimeSpan.FromSeconds(4)), "The crossfade observer did not start.");
            for (int i = 0; i < 128; i++)
            {
                if (i % 16 == 0)
                    queue.SetCrossfadeDuration(5_000 + i); // Future transitions only.
                Require(queue.Read(block) == block.Length / 2, "A control edit interrupted the active fade.");
            }
        }
        finally { finished.Cancel(); }
        Require(await reader.WaitAsync(TimeSpan.FromSeconds(4)) > 0, "No concurrent fade snapshot was sampled.");
        Require(queue.Snapshot.Incoming!.Value.Position == (1 + 32 + 128) * block.Length / 2,
            "A publication reset the active transition cursor.");
        Console.WriteLine($"OK: first crossfade block allocated {entryBytes} bytes, steady blocks allocation-free, concurrent positions coherent.");
    }
}
