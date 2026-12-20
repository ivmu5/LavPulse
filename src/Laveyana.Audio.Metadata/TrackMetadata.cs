using System.Text.Json.Serialization;

namespace Laveyana.Audio.Playback;

public sealed record TrackMetadata(string Title, string? Artist, ReadOnlyMemory<byte> Artwork)
{
    public string? Album { get; init; }
    /// <summary>True when the display title was inferred rather than read from the tag.</summary>
    [JsonIgnore]
    public bool TitleFromFileName { get; internal init; }
}
