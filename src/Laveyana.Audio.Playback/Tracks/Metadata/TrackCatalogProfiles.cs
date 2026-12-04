namespace Laveyana.Audio.Playback;

public sealed record ArtistProfileRecording(Guid Id, string Title, string? Artist, string[] Roles, TrackFile File)
{
    public bool IsCollaboration { get; init; }
}
public sealed record ArtistProfile(Guid? Id, string Name, CatalogTreeNode[] Compositions, ArtistProfileRecording[] Recordings);

internal static class TrackCatalogProfiles
{
    internal static ArtistProfile Build(TrackCatalogSnapshot snapshot, CatalogArtist artist, IReadOnlyDictionary<string, TrackFile> files)
    {
        var artists = snapshot.Artists.ToDictionary(a => a.Id);
        var matched = new Dictionary<string, TrackFile>(StringComparer.Ordinal);
        var recordings = new List<ArtistProfileRecording>();
        foreach (var record in snapshot.Recordings)
        {
            if (record.MediaKey is not { } key || !files.TryGetValue(key, out var file)) continue;
            var roles = record.Artists.Where(c => c.ArtistId == artist.Id).Select(c => c.Role)
                .Concat(record.Versions.SelectMany(v => v.Artists.Where(c => c.ArtistId == artist.Id)
                    .Select(c => c.Role == "Primary" ? "Version: " + v.Kind : c.Role)))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (roles.Length == 0) continue;
            var display = TrackCatalog.Draft(record, artists).Display;
            matched.Add(key, file);
            recordings.Add(new(record.Id, display.Title, display.Artist, roles, file)
            {
                IsCollaboration = record.Artists.Any(c => c.ArtistId == artist.Id && c.Role is ("Primary" or "Featured")) &&
                    record.Artists.Any(c => c.ArtistId != artist.Id && c.Role is ("Primary" or "Featured"))
            });
        }
        return new(artist.Id, artist.Name, TrackCatalog.Tree(snapshot, matched),
            recordings.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToArray());
    }
}
