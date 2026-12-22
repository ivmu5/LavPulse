using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;

internal static partial class Program
{
    private static async Task CheckTrackCatalogAsync(string directory)
    {
        var draft = TrackCatalogText.Parse(new("Song (Alice Remix) (Extended Mix)", "Band feat. Guest"));
        Require(draft.Title == "Song" && draft.Artists.Length == 2 && draft.Versions.Length == 2 &&
            draft.Display.Title == "Song (Alice Remix) (Extended Mix)" && draft.Display.Artist == "Band feat. Guest",
            "Version and credit parsing lost the original text.");
        Require(TrackCatalogText.SplitCredits("Above & Beyond").Length == 1 &&
            TrackCatalogText.SplitCredits("AC/DC").Length == 1 &&
            TrackCatalogText.SplitAmbiguousCredits("David Guetta & Sia").Length == 2,
            "Ambiguous group names must only be split on request.");
        Require(TrackCatalogText.Parse(new("Song - Radio Edit", "Band")).Title == "Song", "Explicit version suffix not extracted.");

        var root = Path.Combine(directory, "structured-catalog");
        var store = new LocalTrackStore(root);
        async Task<TrackFile> Copy(string name, byte marker)
        {
            var file = await store.CopyAsync(TrackFile.FromStream(name,
                () => Task.FromResult<Stream>(new MemoryStream([1, 2, 3, marker]))), default);
            store.Remember(file, []);
            return file;
        }
        var remix = await Copy("Band - Song (Alice Remix).mp3", 1);
        var original = await Copy("Band - Song.mp3", 2);
        var variant = await Copy("Band - Song (Radio Edit).mp3", 3);
        var independent = await Copy("Other - Song.mp3", 4);
        var overrideValue = new TrackDisplayMetadata("Legacy title", "Legacy artist");
        await store.SaveDisplayMetadataAsync(original, overrideValue, default);
        var legacyReader = new LocalTrackStore(root);
        Require(await legacyReader.ReadDisplayMetadataAsync(original, default) == overrideValue &&
            legacyReader.ApplyDisplayMetadata(original, new("Tags", null, default) { TitleFromFileName = true }) is
                { Title: "Legacy title", Artist: "Legacy artist", TitleFromFileName: false },
            "The app did not restore or apply the display override.");
        var remixed = TrackCatalogText.Parse(new("Song (Alice Remix)", "Band feat. Guest"));
        remixed = remixed with { Versions = [new("Remix", "", [new("Alice", Role: "Remixer")])] };
        await store.SaveCatalogBatchAsync([(remix, remixed)], default);
        var first = await store.ReadCatalogAsync(default);
        var virtualRoot = first.Recordings.Single(r => r.MediaKey is null);
        var remixId = first.Recordings.Single(r => r.MediaKey is not null).Id;
        Require(first.Recordings.Single(r => r.Id == remixId).ParentId == virtualRoot.Id, "Virtual original was not created.");
        await store.SaveCatalogBatchAsync([(original, TrackCatalogText.Parse(new("Song", "band feat. Guest"))),
            (variant, TrackCatalogText.Parse(new("Song (Radio Edit)", "Band feat. Guest")) with { ParentId = remixId, AutoGroup = false }),
            (independent, TrackCatalogText.Parse(new("Song", "Other")))], default);
        var next = await store.ReadCatalogAsync(default);
        var originalRecord = next.Recordings.Single(r => r.Id == virtualRoot.Id);
        Require(originalRecord.MediaKey is not null && next.Artists.Count(a => a.Name.Equals("band", StringComparison.OrdinalIgnoreCase)) == 1,
            "Original must reuse virtual ID and normalized artist records.");
        var remixer = next.Artists.Single(a => a.Name == "Alice");
        var profile = await store.ReadArtistProfileAsync(new("Alice", ArtistId: remixer.Id), default);
        Require(profile.Id == remixer.Id && profile.Recordings.Length == 1 &&
            profile.Recordings[0].Id == remixId && profile.Recordings[0].Roles.Contains("Remixer") &&
            !profile.Recordings[0].IsCollaboration,
            "Artist profile did not include remix contributions by stable identity.");
        var band = next.Artists.Single(a => a.Name.Equals("band", StringComparison.OrdinalIgnoreCase));
        var bandProfile = await store.ReadArtistProfileAsync(new(band.Name, ArtistId: band.Id), default);
        Require(bandProfile.Recordings.Length == 3 && bandProfile.Recordings.All(recording => recording.IsCollaboration) &&
            bandProfile.Compositions.Length == 1 &&
            bandProfile.Compositions[0].Id == virtualRoot.Id, "Artist profile lost the recording hierarchy.");
        var nested = next.Recordings.Single(r => r.ParentId == remixId);
        Require(nested.Id != remixId && next.Recordings.Length == 4, "Nested version or unrelated composition incorrectly grouped.");
        var (recording, related) = await store.ReadRecordingDetailsAsync(variant, default);
        Require(recording is { Title: "Song" } && related.Length == 2 &&
            related.Any(row => row.File?.LocalPath == remix.LocalPath) &&
            related.Any(row => row.File?.LocalPath == original.LocalPath) &&
            related.All(row => row.File?.LocalPath != independent.LocalPath),
            "Recording info must find the nested version family without linking another artist's song.");

        var tree = await store.ReadCatalogTreeAsync(default);
        var work = tree.Single(t => t.Id == virtualRoot.Id);
        Require(work.File is not null && work.Children.Single().Children.Single().Id == nested.Id,
            "Playable root and nested version were not preserved in the tree.");
        try
        {
            await store.SaveCatalogBatchAsync([(original, TrackCatalogText.Parse(new("Song", "Band feat. Guest")) with
                { ParentId = nested.Id, AutoGroup = false })], default);
            throw new Exception("Cycle was accepted.");
        }
        catch (InvalidDataException) { }
        var restored = new LocalTrackStore(root);
        Require((await restored.ReadCatalogAsync(default)).Recordings.Single(r => r.Id == virtualRoot.Id).ParentId is null,
            "Rejected update was persisted.");
        Require((await restored.ReadDisplayMetadataAsync(remix, default))?.Title == "Song (Alice Remix)",
            "Structured display metadata was not restored.");
        await store.ClearDerivedAsync(original, removeOriginal: true, default);
        var after = await store.ReadCatalogAsync(default);
        Require(after.Recordings.Single(r => r.Id == virtualRoot.Id).MediaKey is null &&
            after.Recordings.Single(r => r.Id == remixId).ParentId == virtualRoot.Id,
            "Removing original deleted or detached its derivatives.");
        Console.WriteLine("OK: artist identity, version parsing, virtual roots, hierarchy, cycle rejection and catalog persistence.");
    }
}
