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

internal static class TrackImportMetadata
{
    internal static TrackImportMetadataProposal? Analyze(string fileName, TrackMetadata tags)
    {
        var parsed = Parse(fileName);
        return parsed is null ? null : new(fileName, tags.TitleFromFileName ? null : Clean(tags.Title), Clean(tags.Artist), parsed);
    }

    internal static TrackDisplayMetadata? Parse(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName).Trim();
        // Only a dash surrounded by whitespace is a reliable conventional separator.
        // Preserve internal hyphens, feature credits, remix suffixes and remaining dashes.
        for (int i = 1; i < stem.Length - 1; i++)
        {
            if (stem[i] is not ('-' or '–' or '—') ||
                !char.IsWhiteSpace(stem[i - 1]) || !char.IsWhiteSpace(stem[i + 1])) continue;
            string artist = stem[..i].Trim(), title = stem[(i + 1)..].Trim();
            if (artist.Length == 0 || title.Length == 0) return null;
            // Do not guess whether a leading numeric catalogue/track number is an artist.
            if (artist.All(char.IsDigit) && title.Any(c => c is '-' or '–' or '—')) return null;
            return new(title, artist);
        }
        return null;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
