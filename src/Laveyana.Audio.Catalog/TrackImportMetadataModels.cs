namespace Laveyana.Audio.Playback;

/// <summary>Local display values, independent of the source file and its analysis.</summary>
public sealed record TrackDisplayMetadata(string Title, string? Artist);

/// <summary>Independent title/artist alternatives for a single imported file.</summary>
public sealed record TrackImportMetadataProposal(string FileName, string? TaggedTitle, string? TaggedArtist,
    TrackDisplayMetadata Parsed)
{
    public bool TitleConflict => TaggedTitle is not null && !Equivalent(TaggedTitle, Parsed.Title);
    public bool ArtistConflict => TaggedArtist is not null && Parsed.Artist is not null && !Equivalent(TaggedArtist, Parsed.Artist);
    public bool HasConflict => TitleConflict || ArtistConflict;
    public TrackDisplayMetadata Suggested => new(TaggedTitle ?? Parsed.Title, TaggedArtist ?? Parsed.Artist);

    private static bool Equivalent(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string value) =>
        string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
