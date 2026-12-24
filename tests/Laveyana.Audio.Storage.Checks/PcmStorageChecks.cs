using Laveyana.Audio;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

internal static class PcmStorageChecks
{
    internal static async Task RunAsync(string root)
    {
        var media = new ContentAddressedMediaStore(Path.Combine(root, "media"));
        var first = await media.CopyAsync(Source("first.mp3", 1), default);
        var second = await media.CopyAsync(Source("second.mp3", 2), default);
        var alias = first with { Name = "alias.mp3" };
        var store = new PcmFileStore(new QueueLibraryStore(root));
        string directory = store.DirectoryPath;
        const string firstName = "lavpulse-first.pcm";
        const string secondName = "lavpulse-second.pcm";
        const long frames = 3;
        string a = Path.Combine(directory, firstName), b = Path.Combine(directory, secondName);
        Require(store.Candidate(firstName, frames) == a && store.Find(firstName, frames) is null &&
            !Directory.Exists(directory), "PCM candidate resolution touched storage or required an existing file.");
        Require(store.Candidate(firstName, 0) is null && store.Candidate(firstName, long.MaxValue) is null &&
            store.Find(firstName, -1) is null, "Invalid frame count or overflow was accepted.");

        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(a, new byte[(int)frames * CanonicalPcmFormat.Pcm16FrameBytes]);
        await File.WriteAllBytesAsync(b, [1]);
        string unrelated = Path.Combine(directory, "unrelated.pcm");
        string outside = Path.Combine(root, firstName);
        await File.WriteAllBytesAsync(unrelated, [2]);
        await File.WriteAllBytesAsync(outside, [3]);
        Require(store.Find(firstName, frames) == a && store.Find(secondName, frames) is null &&
            store.GetReferenceSize(secondName) == 1, "PCM length validation or partial-size reporting changed.");
        foreach (string invalid in new[] { "../" + firstName, "..\\" + firstName, outside, "wrong.pcm",
            "lavpulse-invalid\0.pcm", "lavpulse-other.wav" })
        {
            Require(store.ResolveReference(invalid) is null, "An invalid PCM reference was accepted.");
            store.DeleteReference(invalid);
        }
        Throws<ArgumentException>(() => store.Evict(outside));
        Require(File.Exists(outside) && File.Exists(a) && File.Exists(unrelated),
            "An invalid path authorized deletion.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Throws<OperationCanceledException>(() => store.CompleteStartupRecovery([], cancelled.Token));
        Throws<ArgumentException>(() => store.CompleteStartupRecovery([(first, a), (second, outside)], default));
        Throws<ArgumentException>(() => store.CompleteStartupRecovery([(first, a), (alias, b)], default));
        Require(File.Exists(a) && File.Exists(b) && store.UnclaimedCount == 0,
            "Cancelled or invalid recovery pruned before validating the complete batch.");

        // Multiple originals can share a manifest reference. The last retained entry owns its lifetime.
        store.CompleteStartupRecovery([(first, a), (alias, a), (second, a)], default);
        Require(!File.Exists(b) && File.Exists(a) && File.Exists(unrelated) && File.Exists(outside) &&
            store.UnclaimedCount == 2, "Startup recovery lost an owned cache or pruned unrelated data.");
        Require(store.TakeUnclaimed([second]).Count == 0 && store.UnclaimedCount == 1,
            "A removed alias authorized eviction of PCM still referenced by a retained original.");
        var unclaimed = store.TakeUnclaimed([]);
        Require(unclaimed.Count == 1 && unclaimed[0].Pcm == a && store.UnclaimedCount == 0,
            "The last unclaimed reference was not returned for eviction.");

        store.CompleteStartupRecovery([(first, a)], default);
        store.ClaimRestored(alias);
        Require(store.UnclaimedCount == 0 && File.Exists(a), "Claiming a restored alias lost its PCM or membership.");
        store.CompleteStartupRecovery([(first, a)], default);
        store.CompleteStartupRecovery([], default);
        Require(store.UnclaimedCount == 0 && !File.Exists(a), "A second startup retained stale unclaimed state.");
        await File.WriteAllBytesAsync(a, [1]);
        store.DeleteReference(firstName);
        store.DeleteReference(firstName);
        store.Evict(b);
        Require(!File.Exists(a) && File.Exists(unrelated) && File.Exists(outside),
            "Explicit deletion or best-effort eviction damaged unrelated data.");

        await CheckCleanupQueueAsync(first, a, b);
        Console.WriteLine("OK: independent PCM ownership, recovery, reference lifetime and per-path eviction.");
    }

    private static async Task CheckCleanupQueueAsync(TrackFile file, string a, string b)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deleted = new List<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var queue = new PcmCleanupQueue((_, path) =>
        {
            started.TrySetResult();
            release.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
            deleted.Add(path);
        });

        // Invalid second entry must not strand the first in _pending.
        Throws<ArgumentException>(() => queue.Enqueue([(file, a), (file, "\0")]));
        Require(queue.DrainSnapshot().IsCompleted, "An invalid batch scheduled work.");
        using (var before = queue.TryPin(a, out var blocked))
            Require(before is not null && blocked is null, "An invalid batch leaked a pending entry.");

        queue.Enqueue([(file, a), (file, a)]);
        try
        {
            await started.Task.WaitAsync(timeout.Token);
            using var pin = queue.TryPin(b, out var unrelated);
            using var same = queue.TryPin(a, out var pending);
            using var alias = queue.TryPin(Path.Combine(Path.GetDirectoryName(a)!, ".", Path.GetFileName(a)), out var aliasPending);
            Require(pin is not null && unrelated is null && same is null && pending is not null &&
                alias is null && ReferenceEquals(aliasPending, pending) && !queue.DrainSnapshot().IsCompleted,
                "Restore pins or per-path completion were not independent.");
            queue.Enqueue([(file, a), (file, b)]);
            release.TrySetResult();
            await pending!.WaitAsync(timeout.Token);
            await queue.DrainSnapshot().WaitAsync(timeout.Token);
            Require(deleted.SequenceEqual([a]), "Pinned or duplicate deletion was scheduled.");
        }
        finally
        {
            release.TrySetResult();
            await queue.DrainSnapshot().WaitAsync(timeout.Token);
        }
        int attempts = 0;
        var failing = new PcmCleanupQueue((_, _) =>
        {
            if (++attempts == 1) throw new IOException("Synthetic failure");
        });
        failing.Enqueue([(file, a)]);
        await failing.DrainSnapshot().WaitAsync(timeout.Token);
        using (var retry = failing.TryPin(a, out var wait))
            Require(retry is not null && wait is null, "Failed eviction left a pending dependency.");
        failing.Enqueue([(file, a)]);
        await failing.DrainSnapshot().WaitAsync(timeout.Token);
        Require(attempts == 2, "Failed deletion could not be retried.");
    }

    private static TrackFile Source(string name, byte value) =>
        TrackFile.FromStream(name, () => Task.FromResult<Stream>(new MemoryStream([value])));

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
