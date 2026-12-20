using System.Runtime.InteropServices;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static async Task CheckProductionPrefetch(string directory, CachedTrack first, CachedTrack second)
    {
        await CachingChecks.CheckPublicContractAsync(directory);
        await CachingChecks.RunPrefetchAsync(directory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await CompareBufferedQueue(first, second, timeout.Token);
        Console.WriteLine("OK: production prefetch crossfade.");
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

}
