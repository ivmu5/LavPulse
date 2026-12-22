using System.Text.Json;
using Laveyana.Audio.Catalog;
using Laveyana.Audio.Metadata;
using Laveyana.Audio.Playback;

internal static class CatalogChecks
{
    internal static Type[] LegacyTypes =>
    [
        typeof(TrackFile), typeof(TrackFolder), typeof(TrackFolderSource),
        typeof(ArtistCreditDraft), typeof(RecordingVersionDraft), typeof(TrackCatalogDraft),
        typeof(CatalogArtist), typeof(CatalogCredit), typeof(CatalogVersion), typeof(CatalogRecording),
        typeof(TrackCatalogSnapshot), typeof(TrackParentOption), typeof(TrackEditorRequest),
        typeof(CatalogTreeNode), typeof(TrackCatalogText), typeof(ArtistProfileRecording),
        typeof(ArtistProfile), typeof(TrackDisplayMetadata), typeof(TrackImportMetadataProposal)
    ];

    internal static async Task RunAsync()
    {
        Require(LegacyTypes.All(t => t.Assembly == typeof(TrackCatalog).Assembly),
            "Catalog contracts were not independently compiled.");
        Require(typeof(TrackCatalog).Assembly.GetReferencedAssemblies().All(a =>
            a.Name != "Laveyana.Audio.Playback" && a.Name != "Laveyana.LavPulse"),
            "Catalog references a playback or application assembly.");

        CheckMetadata();
        CheckCatalog();
        CheckDeepTree();
        await CheckTrackFileAsync();
        Console.WriteLine("OK: standalone catalog contracts, metadata, hierarchy, profiles, JSON and lazy imports.");
    }

    private static void CheckMetadata()
    {
        using var empty = new MemoryStream();
        var inferred = AudioMetadataReader.ReadDisplayTags(empty, "A - B.wav");
        var parsed = TrackImportMetadata.Analyze("A - B.wav", inferred)!;
        Require(!parsed.HasConflict && parsed.Suggested == new TrackDisplayMetadata("B", "A"),
            "Filename fallback was treated as a tag.");

        var tagged = new TrackMetadata("Tag title", "Tag artist", default);
        var conflict = TrackImportMetadata.Analyze("File artist — File title - Remix.mp3", tagged)!;
        Require(conflict.TitleConflict && conflict.ArtistConflict &&
            conflict.Parsed.Title == "File title - Remix" &&
            conflict.Suggested == new TrackDisplayMetadata("Tag title", "Tag artist"),
            "Independent filename and tag alternatives were lost.");
        Require(TrackImportMetadata.Analyze("AC-DC.mp3", tagged) is null &&
            TrackImportMetadata.Analyze("01 - A - B.mp3", tagged) is null,
            "Ambiguous names were split.");
        Require(!TrackImportMetadata.Analyze("Artist – Song.mp3", new("song", " ARTIST ", default))!.HasConflict,
            "Case or whitespace generated a false conflict.");

        var draft = TrackCatalogText.Parse(new("Song (Alice Remix) (Extended Mix)", "Band feat. Guest"));
        Require(draft.Title == "Song" && draft.Artists.Length == 2 && draft.Versions.Length == 2 &&
            draft.Display.Title == "Song (Alice Remix) (Extended Mix)" && draft.Display.Artist == "Band feat. Guest",
            "The original display text was lost.");
        Require(TrackCatalogText.SplitCredits("Above & Beyond").Length == 1 &&
            TrackCatalogText.SplitCredits("AC/DC").Length == 1 &&
            TrackCatalogText.SplitAmbiguousCredits("David Guetta & Sia").Length == 2,
            "Ambiguous group names must only be split on request.");
        Require(TrackCatalogText.Parse(new("Song - Radio Edit", "Band")).Title == "Song",
            "Explicit version suffix not extracted.");
        Require(TrackCatalogText.Normalize("  Cafe\u0301  ") == TrackCatalogText.Normalize("CAFÉ"),
            "Unicode normalization changed.");
        Require(TrackCatalogText.Suggestions("Artist", "artist", "Other Artist")[0] == "Artist",
            "Preferred and corroborated suggestion did not rank first.");
    }

    private static string Key(char digit) => new string(digit, 64) + ".mp3";
    private static TrackCatalogDraft Draft(string title, string artist) =>
        TrackCatalogText.Parse(new(title, artist));

    private static void CheckCatalog()
    {
        string remixKey = Key('A'), originalKey = Key('B'), nestedKey = Key('C'), otherKey = Key('D');
        var remix = Draft("Song (Remix)", "Band feat. Guest") with
        {
            Versions = [new("Remix", "", [new("Alice", Role: "Remixer")])]
        };
        var first = TrackCatalog.Apply(TrackCatalogSnapshot.Empty, [(remixKey, remix)]);
        var virtualId = first.Recordings.Single(r => r.MediaKey is null).Id;
        var remixId = first.Recordings.Single(r => r.MediaKey == remixKey).Id;
        Require(first.Recordings.Single(r => r.Id == remixId).ParentId == virtualId,
            "Virtual original was not created.");

        var next = TrackCatalog.Apply(first,
        [
            (originalKey, Draft("Song", "band feat. Guest")),
            (nestedKey, Draft("Song (Radio Edit)", "Band feat. Guest") with { ParentId = remixId, AutoGroup = false }),
            (otherKey, Draft("Song", "Other"))
        ]);
        Require(first.Recordings.Single(r => r.Id == virtualId).MediaKey is null &&
            next.Recordings.Single(r => r.Id == virtualId).MediaKey == originalKey &&
            next.Artists.Count(a => a.Name.Equals("band", StringComparison.OrdinalIgnoreCase)) == 1,
            "Virtual root or artist ID changed, or input snapshot was mutated.");
        var nested = next.Recordings.Single(r => r.MediaKey == nestedKey);

        Dictionary<string, TrackFile> files = next.Recordings.Where(r => r.MediaKey is not null)
            .ToDictionary(r => r.MediaKey!, r => TrackFile.FromStream(r.Title + ".mp3",
                () => Task.FromResult<Stream>(new MemoryStream())));
        var work = TrackCatalog.Tree(next, files).Single(n => n.Id == virtualId);
        Require(work.File is not null && work.Children.Single().Children.Single().Id == nested.Id,
            "The explicit nested version was lost.");

        var alice = next.Artists.Single(a => a.Name == "Alice");
        var profile = TrackCatalogProfiles.Build(next, alice, files);
        Require(profile.Recordings.Single().Id == remixId && profile.Recordings[0].Roles.Contains("Remixer") &&
            !profile.Recordings[0].IsCollaboration, "Remixer profile was incorrect.");
        var band = next.Artists.Single(a => a.Name == "Band");
        var bandProfile = TrackCatalogProfiles.Build(next, band, files);
        Require(bandProfile.Recordings.Length == 3 && bandProfile.Recordings.All(r => r.IsCollaboration) &&
            bandProfile.Compositions.Single().Id == virtualId, "Collaboration hierarchy was lost.");

        string persisted = JsonSerializer.Serialize(next);
        var restored = JsonSerializer.Deserialize<TrackCatalogSnapshot>(persisted)!;
        TrackCatalog.Validate(restored);
        Require(JsonSerializer.Serialize(restored) == persisted, "Catalog JSON changed on round trip.");
        Throws<InvalidDataException>(() => TrackCatalog.Apply(next,
            [(originalKey, Draft("Song", "Band feat. Guest") with { ParentId = nested.Id, AutoGroup = false })]));
        Require(next.Recordings.Single(r => r.Id == virtualId).ParentId is null,
            "Rejected cycle mutated the input.");

        Throws<InvalidDataException>(() => TrackCatalog.Apply(next, [("../bad.mp3", Draft("Bad", "Band"))]));
        Throws<InvalidDataException>(() => TrackCatalog.Validate(next with
        {
            Recordings = [.. next.Recordings, next.Recordings[0]]
        }));
        var after = TrackCatalog.Remove(next, originalKey);
        Require(after.Recordings.Single(r => r.Id == virtualId).MediaKey is null &&
            after.Recordings.Single(r => r.Id == remixId).ParentId == virtualId,
            "Removing an original detached its derivatives.");
        TrackCatalog.Validate(after);
        Require(ReferenceEquals(after, TrackCatalog.Remove(after, Key('E'))), "Unknown removal changed the snapshot.");
    }

    private static void CheckDeepTree()
    {
        const int depth = 2048;
        var records = new CatalogRecording[depth];
        string key = Key('F');
        for (int i = 0; i < records.Length; i++)
            records[i] = new(Guid.NewGuid(), i == depth - 1 ? key : null, "Node", [], [],
                i == 0 ? null : records[i - 1].Id, false);
        var snapshot = new TrackCatalogSnapshot([], records);
        TrackCatalog.Validate(snapshot);
        var nodes = TrackCatalog.Tree(snapshot, new Dictionary<string, TrackFile>
        {
            [key] = TrackFile.FromStream("leaf.mp3", () => Task.FromResult<Stream>(new MemoryStream()))
        });
        int count = 0;
        while (nodes.Length != 0)
        {
            var node = nodes.Single();
            count++;
            nodes = node.Children;
            if (nodes.Length == 0) Require(node.File is not null, "Deep tree lost its playable leaf.");
        }
        Require(count == depth, "Deep hierarchy was truncated.");
    }

    private static async Task CheckTrackFileAsync()
    {
        int opens = 0;
        MemoryStream? opened = null;
        var file = TrackFile.FromStream("B.MP3", () =>
        {
            opens++;
            opened = new MemoryStream([1, 2, 3]);
            return Task.FromResult<Stream>(opened);
        });
        Require(opens == 0 && file.OpenCopySource is not null, "Stream was not lazy.");
        using var destination = new MemoryStream();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await file.CopyToAsync(destination, cancelled.Token);
            throw new InvalidOperationException("Cancelled copy succeeded.");
        }
        catch (OperationCanceledException) { }
        Require(opens == 0, "Cancelled copy opened the backing stream.");
        await file.CopyToAsync(destination, default);
        Require(opens == 1 && opened is { CanRead: false } && destination.ToArray().SequenceEqual(new byte[] { 1, 2, 3 }),
            "The lazy copy failed to transfer or dispose the source.");
        var alias = file with { Name = "A.mp3" };
        Require(alias.OpenCopySource is not null, "Renaming a streaming file lost the direct source.");
        var replacement = file with { CopyToAsync = (_, _) => Task.CompletedTask };
        Require(replacement.OpenCopySource is null, "Replaced copy delegate exposed an unrelated source.");
        Require(TrackFile.IsMp3(file.Name) && TrackFile.IsKnownAudio("file.OPUS") &&
            TrackFile.StorageExtension("file.OGA") == ".ogg" && !TrackFile.IsKnownAudio("file.exe"),
            "Audio extension policy changed.");
        Throws<InvalidDataException>(() => TrackFile.StorageExtension("file.exe"));
        Throws<NotSupportedException>(() => ((IList<string>)TrackFile.StorageExtensions)[0] = ".exe");
        Require(TrackFile.IsKnownAudio("file.mp3"), "The storage extension registry was mutable.");
        Require(TrackFolder.FromFiles("folder", [file, alias]).Files[0].Name == alias.Name, "Folder sort changed.");

        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, [4, 5]);
            var local = TrackFile.FromPath(path);
            using var output = new MemoryStream();
            await local.CopyToAsync(output, default);
            Require(local.LocalPath == path && output.ToArray().SequenceEqual(new byte[] { 4, 5 }),
                "Path-backed import did not preserve the path and bytes.");
        }
        finally { File.Delete(path); }
    }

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
