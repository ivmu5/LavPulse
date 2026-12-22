namespace Laveyana.Audio.Playback;

public sealed record ArtistProfileRecording(Guid Id, string Title, string? Artist, string[] Roles, TrackFile File)
{
    public bool IsCollaboration { get; init; }
}
public sealed record ArtistProfile(Guid? Id, string Name, CatalogTreeNode[] Compositions, ArtistProfileRecording[] Recordings);
