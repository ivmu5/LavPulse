using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Catalog;

public static class TrackImportMetadata
{
    public static TrackImportMetadataProposal? Analyze(string fileName, TrackMetadata tags)
    {
        var parsed = Parse(fileName);
        return parsed is null ? null : new(fileName, tags.TitleFromFileName ? null : Clean(tags.Title), Clean(tags.Artist), parsed);
    }

    public static TrackDisplayMetadata? Parse(string fileName)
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
            if (artist.All(char.IsDigit)) return null;
            return new(title, artist);
        }
        return null;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
