using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

internal static class QueueLibraryChecks
{
    internal static async Task RunAsync(string root)
    {
        string media = Path.Combine(root, "media"), manifest = Path.Combine(root, "queue.json");
        var originals = new ContentAddressedMediaStore(media);
        var first = await originals.CopyAsync(Source("first.mp3", 1), default);
        var second = await originals.CopyAsync(Source("second.mp3", 2), default);
        var alias = first with { Name = "alias.mp3" };
        string firstId = Path.GetFileNameWithoutExtension(first.LocalPath!);
        string secondId = Path.GetFileNameWithoutExtension(second.LocalPath!);
        Require(originals.GetOwnedMediaKey(first) == firstId + ".mp3" &&
            originals.GetOwnedMediaKey(first with { LocalPath = Path.Combine(root, firstId + ".mp3") }) is null,
            "Media ownership accepted an external path.");
        var queue = new QueueLibraryStore(root);
        Require(!(await queue.RestoreAsync(default)).CanPruneQueueCache, "Missing queue authorized pruning.");

        // Legacy manifests had no Library field. Their queue is also the membership source.
        string legacy = $$"""{"Tracks":[{"Id":"{{firstId}}","Name":"first.mp3"},{"Id":"{{secondId}}","Name":"second.mp3"},{"Id":"{{firstId}}","Name":"alias.mp3"}],"Current":"{{secondId}}"}""";
        await File.WriteAllTextAsync(manifest, legacy);
        var restored = await queue.RestoreAsync(default);
        Require(restored.CanPruneQueueCache && ReferenceEquals(restored.Current, restored.Tracks[1]) &&
            restored.Tracks.Select(f => f.Name).SequenceEqual(["first.mp3", "second.mp3"]) &&
            restored.LibraryFiles.Length == 3 && queue.MembershipCount == 3,
            "Legacy membership, deduplication, order or current reference was lost.");
        Require(await File.ReadAllTextAsync(manifest) == legacy, "Restoration rewrote the legacy manifest.");

        // The serialized shape must stay readable by the previous application.
        var compatibility = new StoredQueue([new(firstId, "first.mp3")], firstId,
            [new(new(firstId, "first.mp3"), [new("folder", "Folder")])]);
        await queue.SaveAsync(compatibility);
        string expected = $$"""{"Tracks":[{"Id":"{{firstId}}","Name":"first.mp3"}],"Current":"{{firstId}}","Library":[{"Track":{"Id":"{{firstId}}","Name":"first.mp3"},"Folders":[{"Id":"folder","Name":"Folder"}]}]}""";
        Require(await File.ReadAllTextAsync(manifest) == expected, "The existing queue.json shape changed.");

        var folders = new[] { new StoredFolder("a", "A"), new StoredFolder("b", "B") };
        Require(queue.Remember(first, folders) && !queue.Remember(first, folders) &&
            queue.Remember(alias, folders) && queue.Remember(first, [new("ab", "Other")]),
            "Distinct folder identities or aliases were lost.");
        folders[0] = new("wrong", "Wrong");
        var visible = queue.LibrarySnapshot();
        var nested = visible.First(e => e.Folders.Length == 2);
        nested.Folders[0] = new("wrong", "Wrong");
        Require(queue.LibrarySnapshot().Any(e => e.Folders.Length == 2 && e.Folders[0].Id == "a"),
            "A caller changed owned membership state.");
        var tree = await queue.OpenLibrary(queue.LibrarySnapshot()).ReadAsync(default);
        var a = tree.Children.Single(f => f.Name == "A");
        var b = (await a.ReadAsync(default)).Children.Single();
        var listing = await b.ReadAsync(default);
        Require(ReferenceEquals(listing, await b.ReadAsync(default)) &&
            listing.Files.Select(f => f.Name).SequenceEqual(["alias.mp3", "first.mp3"]),
            "Lazy sorted folder listing or its caching changed.");

        TrackFile[] pending = [second, first];
        var write = queue.CaptureWrite(pending, first);
        pending[0] = alias;
        Require(queue.ForgetLibraryItem(a.Id, null) == 2 && queue.ForgetLibraryItem("", null) == 0,
            "Removing a subtree affected another path or the library root.");
        await write();
        var reopened = new QueueLibraryStore(root);
        var captured = await reopened.RestoreAsync(default);
        Require(captured.Tracks.Select(f => f.Name).SequenceEqual(["second.mp3", "first.mp3"]) &&
            ReferenceEquals(captured.Current, captured.Tracks[1]) &&
            reopened.LibrarySnapshot().Count(e => e.Folders.Length == 2) == 2,
            "Deferred write observed edits made after capture.");
        string wavePath = Path.Combine(media, firstId + ".wav");
        await File.WriteAllBytesAsync(wavePath, [1]);
        var wave = TrackFile.FromPath(wavePath);
        queue.Remember(wave, []);
        File.Delete(first.LocalPath!);
        queue.ForgetMedia(first);
        Require(queue.LibrarySnapshot().All(e => e.Track.Id != firstId || e.Track.Name == wave.Name),
            "Forgetting deleted media removed another extension or retained aliases.");

        string missingId = new('F', 64);
        foreach (var bad in new[]
        {
            new StoredQueue([null!], null, []),
            new StoredQueue([new(missingId, "missing.mp3")], null, []),
            new StoredQueue([], missingId, []),
            new StoredQueue(null!, null, []),
            new StoredQueue([new("../outside", "outside.mp3")], null, []),
        })
        {
            await queue.SaveAsync(bad);
            Require(!(await new QueueLibraryStore(root).RestoreAsync(default)).CanPruneQueueCache,
                "Invalid or incomplete queue authorized pruning.");
        }
        await File.WriteAllTextAsync(manifest, "{malformed");
        Require(!(await queue.RestoreAsync(default)).CanPruneQueueCache, "Malformed JSON authorized pruning.");
        await queue.SaveAsync(new([], null, []));
        Require((await new QueueLibraryStore(root).RestoreAsync(default)).CanPruneQueueCache,
            "A valid empty queue did not authorize pruning.");

        byte[] before = await File.ReadAllBytesAsync(manifest);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await ThrowsCancelled(() => queue.SaveAsync(compatibility, cancelled.Token));
        await ThrowsCancelled(() => queue.RestoreAsync(cancelled.Token));
        Require((await File.ReadAllBytesAsync(manifest)).SequenceEqual(before), "Cancelled save changed the manifest.");
        Console.WriteLine("OK: independent queue and library membership storage, compatibility and recovery.");
    }

    private static TrackFile Source(string name, byte value) =>
        TrackFile.FromStream(name, () => Task.FromResult<Stream>(new MemoryStream([value])));

    private static async Task ThrowsCancelled(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Expected cancellation.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
