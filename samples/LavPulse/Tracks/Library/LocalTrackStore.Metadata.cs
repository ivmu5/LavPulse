using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class LocalTrackStore
{
    internal TrackDisplayMetadata? GetDisplayMetadata(TrackFile file) => _catalogStore.GetDisplayMetadata(file.LocalPath);

    internal Task<TrackDisplayMetadata?> ReadDisplayMetadataAsync(TrackFile file, CancellationToken token) =>
        _catalogStore.ReadDisplayMetadataAsync(file, token);

    internal Task SaveDisplayMetadataAsync(TrackFile file, TrackDisplayMetadata value, CancellationToken token) =>
        _catalogStore.SaveDisplayMetadataAsync(file, value, token);

    internal TrackMetadata ApplyDisplayMetadata(TrackFile file, TrackMetadata tags) =>
        GetDisplayMetadata(file) is { } value && (tags.Title != value.Title || tags.Artist != value.Artist || tags.TitleFromFileName)
            ? tags with { Title = value.Title, Artist = value.Artist, TitleFromFileName = false }
            : tags;
}
