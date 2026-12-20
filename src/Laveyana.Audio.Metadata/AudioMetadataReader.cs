using Laveyana.Audio.Playback;
using NVorbis;

namespace Laveyana.Audio.Metadata;

/// <summary>Reads display tags and MP3 bitstream properties without PCM conversion, a track catalog or UI.</summary>
public static class AudioMetadataReader
{
    /// <summary>Reads ID3v2 or Vorbis display tags, falling back to the file name.
    /// The caller retains stream ownership. For MP3, start at the ID3 header; seekable Ogg streams are rewound.</summary>
    public static TrackMetadata ReadDisplayTags(Stream source, string fileName)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        string fallback = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        if (!string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase))
        {
            if (source.CanSeek && (extension.ToLowerInvariant() is ".ogg" or ".oga"))
            {
                try
                {
                    source.Position = 0;
                    using var reader = new VorbisReader(source, closeOnDispose: false);
                    var tags = reader.Tags;
                    return new TrackMetadata(string.IsNullOrWhiteSpace(tags.Title) ? fallback : tags.Title,
                        string.IsNullOrWhiteSpace(tags.Artist) ? null : tags.Artist, ReadOnlyMemory<byte>.Empty)
                    { Album = string.IsNullOrWhiteSpace(tags.Album) ? null : tags.Album, TitleFromFileName = string.IsNullOrWhiteSpace(tags.Title) };
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException)
                { System.Diagnostics.Debug.WriteLine(ex.Message); }
            }
            return new TrackMetadata(fallback, null, ReadOnlyMemory<byte>.Empty) { TitleFromFileName = true };
        }

        var mp3Tags = Mp3Tags.Read(source);
        return new TrackMetadata(mp3Tags.Title ?? fallback, mp3Tags.Artist, mp3Tags.Artwork ?? [])
        {
            Album = mp3Tags.Album,
            TitleFromFileName = string.IsNullOrWhiteSpace(mp3Tags.Title)
        };
    }

    /// <summary>Scans a readable, seekable MP3 stream from its beginning; returns null if no compatible audio frames are found.
    /// Does not dispose the stream or restore its original position.</summary>
    public static TrackAudioInfo? ReadMp3AudioInfo(Stream source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!source.CanSeek || !source.CanRead)
            throw new NotSupportedException("MP3 stream properties require a readable, seekable stream.");
        return Mp3AudioInfoReader.Read(source, token);
    }
}
