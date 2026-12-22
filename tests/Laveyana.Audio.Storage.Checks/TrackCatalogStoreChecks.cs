using System.Text.Json;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

internal static class TrackCatalogStoreChecks
{
    public static async Task RunAsync(string root)
    {
        var library = new QueueLibraryStore(root);
        var media = new ContentAddressedMediaStore(Path.Combine(root, "media"));
        var store = new TrackCatalogStore(library);
        var original = await AddAsync("original.oga", 1);
        var unindexed = await AddAsync("unindexed.mp3", 2);
        var alias = original with { Name = "alias.ogg" };
        library.Remember(alias, [new("alias", "Aliases")]);
        var external = original with { LocalPath = Path.Combine(root, Path.GetFileName(original.LocalPath!)) };
        File.Copy(original.LocalPath!, external.LocalPath!);
        string key = Path.GetFileName(original.LocalPath!);
        string catalogPath = Path.Combine(root, "catalog-v1.json");
        string metadataFolder = Path.Combine(root, "metadata-v1");
        string overridePath = Path.Combine(metadataFolder, key + ".json");
        Directory.CreateDirectory(metadataFolder);

        Require((await store.ReadSnapshotAsync(default)).Recordings.Length == 0, "A new library has a catalog.");
        string legacyOverride = """{"Title":"Legacy","Artist":"Override"}""";
        await File.WriteAllTextAsync(overridePath, legacyOverride);
        var legacy = new TrackDisplayMetadata("Legacy", "Override");
        Require(await store.ReadDisplayMetadataAsync(alias, default) == legacy &&
            store.GetDisplayMetadata(original.LocalPath) == legacy &&
            store.GetDisplayMetadataSize(alias) == legacyOverride.Length,
            "The legacy override did not resolve through the canonical Ogg alias.");
        await store.SaveDisplayMetadataAsync(alias, legacy, default);
        Require(await File.ReadAllTextAsync(overridePath) == legacyOverride, "The legacy override JSON changed.");

        var foreignDraft = new TrackCatalogDraft("External", [], []);
        await ThrowsAsync<InvalidDataException>(() => store.SaveBatchAsync([(external, foreignDraft)], default));
        await ThrowsAsync<InvalidDataException>(() => store.SaveDisplayMetadataAsync(external, legacy, default));
        await ThrowsAsync<InvalidDataException>(() => store.DeleteTrackAsync(external, default));
        Require(await store.ReadDisplayMetadataAsync(external, default) is null && File.Exists(external.LocalPath),
            "An external original with a canonical filename was treated as library media.");

        const string artistId = "11111111-1111-1111-1111-111111111111";
        const string recordingId = "22222222-2222-2222-2222-222222222222";
        string fixture = $$"""
            {"Artists":[{"Id":"{{artistId}}","Name":"Band"}],"Recordings":[{"Id":"{{recordingId}}","MediaKey":"{{key}}","Title":"Structured","Artists":[{"ArtistId":"{{artistId}}","JoinPhrase":"","Role":"Primary"}],"Versions":[{"Kind":"Remix","Detail":"","Artists":[{"ArtistId":"{{artistId}}","JoinPhrase":"","Role":"Remixer"}]}],"ParentId":null,"AutomaticParent":true}]}
            """;
        await File.WriteAllTextAsync(catalogPath, fixture);
        store = new(library);
        Require((await store.ReadDisplayMetadataAsync(original, default))?.Title == "Structured (Band Remix)",
            "Structured metadata lost precedence over the legacy file.");
        var loaded = await store.ReadSnapshotAsync(default);
        var record = loaded.Recordings.Single();
        Require(record.Id == Guid.Parse(recordingId) && record.MediaKey == key, "The v1 fixture lost its recording identity.");

        loaded.Artists[0] = new(Guid.NewGuid(), "Mutated");
        record.Artists[0] = record.Artists[0] with { Role = "Mutated" };
        record.Versions[0].Artists[0] = record.Versions[0].Artists[0] with { Role = "Mutated" };
        record.Versions[0] = record.Versions[0] with { Kind = "Mutated" };
        loaded.Recordings[0] = record with { Title = "Mutated" };
        store.GetCatalogCredits(alias.LocalPath)![0] = new("Mutated");
        Require((await store.ReadSnapshotAsync(default)).Recordings.Single() is { Title: "Structured" } isolated &&
            isolated.Artists[0].Role == "Primary" && isolated.Versions[0].Artists[0].Role == "Remixer" &&
            store.GetCatalogCredits(original.LocalPath)!.Single().Name == "Band",
            "A caller mutated arrays owned by the catalog index.");

        var profile = await store.ReadArtistProfileAsync(new("  band "), default);
        var tree = await store.ReadTreeAsync(default);
        Require(profile.Id == Guid.Parse(artistId) && profile.Recordings.Single().Id == record.Id &&
            store.ListFiles().Select(file => file.Name).SequenceEqual(["original.oga", "unindexed.mp3"]) &&
            tree.Any(node => node.File?.LocalPath == unindexed.LocalPath),
            "Artist lookup, canonical alias ordering or unindexed tree entries changed.");

        foreach (string damaged in new[] { "{broken", """{"Artists":[],"Recordings":[null]}""" })
        {
            await File.WriteAllTextAsync(catalogPath, damaged);
            var recovering = new TrackCatalogStore(library);
            Require(await recovering.ReadDisplayMetadataAsync(original, default) == legacy,
                "A damaged catalog suppressed readable legacy metadata.");
            await ThrowsAsync<InvalidDataException>(() => recovering.ReadSnapshotAsync(default));
            await ThrowsAsync<InvalidDataException>(() => recovering.SaveBatchAsync([(original, foreignDraft)], default));
            await ThrowsAsync<InvalidDataException>(() => recovering.DeleteTrackAsync(original, default));
            Require(await File.ReadAllTextAsync(catalogPath) == damaged && File.Exists(original.LocalPath),
                "A damaged catalog or original was overwritten during recovery.");
            await File.WriteAllTextAsync(catalogPath, fixture);
            Require((await recovering.ReadSnapshotAsync(default)).Recordings.Single().Id == record.Id,
                "The store did not retry after restoring a damaged catalog.");
        }

        string backup = catalogPath + ".backup";
        File.Move(catalogPath, backup);
        Directory.CreateDirectory(catalogPath);
        await ThrowsReplacementFailureAsync(() => store.SaveBatchAsync([(original, foreignDraft)], default));
        Require(store.GetCatalogDisplay(original.LocalPath)?.Title == "Structured (Band Remix)" &&
            !Directory.EnumerateFiles(root, "*.tmp").Any(),
            "A failed catalog replacement published the new index or leaked a temporary file.");
        Directory.Delete(catalogPath);
        File.Move(backup, catalogPath);

        var missing = unindexed with { LocalPath = Path.Combine(root, "media", new string('A', 64) + ".mp3") };
        await ThrowsAsync<InvalidDataException>(() => store.SaveBatchAsync(
            [(unindexed, new("Unsaved", [], [])), (missing, foreignDraft)], default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => store.SaveBatchAsync([(original, foreignDraft)], cancelled.Token));
        Require(await File.ReadAllTextAsync(catalogPath) == fixture,
            "An invalid batch or cancelled write partially changed the catalog.");

        var third = await AddAsync("third.mp3", 3);
        await Task.WhenAll(store.SaveBatchAsync([(unindexed, new("Second", [], []))], default),
            store.SaveBatchAsync([(third, new("Third", [], []))], default));
        var persisted = await new TrackCatalogStore(library).ReadSnapshotAsync(default);
        Require(persisted.Recordings.Any(row => row.Title == "Second") && persisted.Recordings.Any(row => row.Title == "Third"),
            "Competing catalog edits lost a persisted recording.");
        Require(await File.ReadAllTextAsync(catalogPath) == JsonSerializer.Serialize(persisted),
            "The source-generated writer changed the catalog JSON shape.");

        var metadataOnly = await AddAsync("metadata-only.mp3", 4);
        string metadataOnlyPath = Path.Combine(metadataFolder, Path.GetFileName(metadataOnly.LocalPath!) + ".json");
        foreach (string damaged in new[] { "{broken", """{"Title":" ","Artist":"Band"}""" })
        {
            await File.WriteAllTextAsync(metadataOnlyPath, damaged);
            Require(await store.ReadDisplayMetadataAsync(metadataOnly, default) is null, "A damaged override was cached.");
        }
        await Task.WhenAll(store.SaveDisplayMetadataAsync(metadataOnly, new("First", null), default),
            store.SaveDisplayMetadataAsync(metadataOnly, new("Second", null), default));
        var onDisk = await new TrackCatalogStore(library).ReadDisplayMetadataAsync(metadataOnly, default);
        Require(onDisk == store.GetDisplayMetadata(metadataOnly.LocalPath) && onDisk?.Title == "Second",
            "Competing override writes left the cache out of sync with disk.");
        await ThrowsAsync<OperationCanceledException>(() => store.SaveDisplayMetadataAsync(metadataOnly, legacy, cancelled.Token));
        Require(await new TrackCatalogStore(library).ReadDisplayMetadataAsync(metadataOnly, default) == onDisk,
            "A cancelled override changed its persisted value.");

        File.Move(catalogPath, backup);
        Directory.CreateDirectory(catalogPath);
        await ThrowsReplacementFailureAsync(() => store.DeleteTrackAsync(alias, default));
        Require(!File.Exists(original.LocalPath) &&
            store.GetCatalogDisplay(alias.LocalPath)?.Title == "Structured (Band Remix)",
            "An interrupted deletion published an uncommitted catalog.");
        Directory.Delete(catalogPath);
        File.Move(backup, catalogPath);
        await store.DeleteTrackAsync(alias, default);
        Require(!File.Exists(original.LocalPath) && !File.Exists(overridePath) &&
            library.LibrarySnapshot().All(entry => entry.Track.Id != key[..64]) &&
            store.GetDisplayMetadata(alias.LocalPath) is null,
            "Deleting with an alias left the original, metadata or memberships behind.");
        Require((await new TrackCatalogStore(library).ReadSnapshotAsync(default)).Recordings.All(row => row.Id != record.Id),
            "Deletion was not persisted.");

        async Task<TrackFile> AddAsync(string name, byte marker)
        {
            var file = await media.CopyAsync(TrackFile.FromStream(name,
                () => Task.FromResult<Stream>(new MemoryStream([marker]))), default);
            library.Remember(file, []);
            return file;
        }
    }

    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static async Task ThrowsReplacementFailureAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("Expected a filesystem replacement failure.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
