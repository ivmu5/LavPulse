using Laveyana.Audio.Catalog;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;

internal static partial class Program
{
    private static async Task CheckImportMetadataAsync(string directory)
    {
        var absent = new TrackMetadata("A - B", null, default) { TitleFromFileName = true };
        var parsed = TrackImportMetadata.Analyze("A - B.mp3", absent)!;
        Require(!parsed.HasConflict && parsed.Suggested == new TrackDisplayMetadata("B", "A"), "Filename fallback was treated as a real tag.");
        var tagged = new TrackMetadata("Tag title", "Tag artist", default) { Album = "Album" };
        var conflict = TrackImportMetadata.Analyze("File artist — File title - Remix.mp3", tagged)!;
        Require(conflict.TitleConflict && conflict.ArtistConflict && conflict.Parsed.Title == "File title - Remix",
            "Independent filename conflicts or remaining delimiters were lost.");
        Require(conflict.Suggested == new TrackDisplayMetadata("Tag title", "Tag artist"), "Tags must be the conservative default.");
        Require(TrackImportMetadata.Analyze("AC-DC.mp3", tagged) is null, "Internal hyphen was split.");
        Require(TrackImportMetadata.Analyze("01 - A - B.mp3", tagged) is null, "Ambiguous numbered prefix was guessed.");
        var same = TrackImportMetadata.Analyze("Artist – Song.mp3", new("song", " ARTIST ", default))!;
        Require(!same.HasConflict, "Case and whitespace generated a false conflict.");

        string root = Path.Combine(directory, "import-metadata");
        var store = new LocalTrackStore(root);
        var original = TrackFile.FromStream("File artist - File title.mp3", () =>
            Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3, 4 })));
        var local = await store.CopyAsync(original, default);
        var selected = new TrackDisplayMetadata(conflict.Parsed.Title, conflict.TaggedArtist);
        byte[] before = await File.ReadAllBytesAsync(local.LocalPath!);
        await store.SaveDisplayMetadataAsync(local, selected, default);
        var restored = new LocalTrackStore(root);
        Require(await restored.ReadDisplayMetadataAsync(local, default) == selected, "Metadata selection did not persist.");
        var effective = restored.ApplyDisplayMetadata(local, tagged);
        Require(effective.Title == selected.Title && effective.Artist == selected.Artist && effective.Album == "Album",
            "Mixed field selection did not preserve the other tags.");
        byte[] after = await File.ReadAllBytesAsync(local.LocalPath!);
        Require(before.SequenceEqual(after), "Original audio was modified.");
        var alias = await store.CopyAsync(original with { Name = "Another artist - Another title.mp3" }, default);
        Require(await restored.ReadDisplayMetadataAsync(alias, default) == selected, "Reimport lost the content-addressed selection.");
        await restored.ClearDerivedAsync(local, removeOriginal: false, default);
        Require(await new LocalTrackStore(root).ReadDisplayMetadataAsync(local, default) == selected, "Clearing analysis removed the selected metadata.");
        await restored.ClearDerivedAsync(local, removeOriginal: true, default);
        Require(await new LocalTrackStore(root).ReadDisplayMetadataAsync(local, default) is null, "Removing original left its metadata override.");
        Console.WriteLine("OK: filename metadata parsing, mixed choices, local persistence and unchanged source bytes.");
    }
}
