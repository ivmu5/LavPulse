using System.Text.Json;
using Laveyana.Audio.Metadata;
using Laveyana.Audio.Playback;

internal static partial class MetadataChecks
{
    internal static void CheckPublicContract()
    {
        byte[] tag = CreateId3();
        using var forwardOnly = new ForwardOnlyStream(tag);
        var tagged = AudioMetadataReader.ReadDisplayTags(forwardOnly, "Fallback.MP3");
        Require(tagged.Title == "Song" && tagged.Artist == "Artist" && tagged.Album == "Album" &&
            tagged.Artwork.Span.SequenceEqual(new byte[] { 0xff, 0xd8, 0xff, 7 }) &&
            !tagged.TitleFromFileName && forwardOnly.CanRead, "Public ID3 entry point lost tags, artwork, or stream ownership.");

        using var truncated = new MemoryStream(tag[..^1]);
        var fallback = AudioMetadataReader.ReadDisplayTags(truncated, "Fallback.mp3");
        Require(fallback.Title == "Fallback" && fallback.TitleFromFileName && fallback.Artwork.IsEmpty &&
            fallback.Artist is null && fallback.Album is null && truncated.CanRead,
            "Incomplete ID3 tags must fall back without partial metadata.");

        using var malformed = new MemoryStream([.. "ID3"u8, 3, 0, 0, 0x7f, 0x7f, 0x7f, 0x7f]);
        Require(AudioMetadataReader.ReadDisplayTags(malformed, "Too large.mp3").TitleFromFileName,
            "Oversized ID3 size was not rejected.");
        using var noTags = new MemoryStream();
        var unknown = AudioMetadataReader.ReadDisplayTags(noTags, "Recording.wav");
        Require(unknown.Title == "Recording" && unknown.TitleFromFileName && unknown.Artwork.IsEmpty,
            "Formats without a display-tag reader must use the existing fallback.");

        // Actual, self-contained Vorbis stream rather than a mock tag object.
        using var vorbis = new MemoryStream(Convert.FromBase64String(TaggedVorbis));
        vorbis.Position = 5;
        var ogg = AudioMetadataReader.ReadDisplayTags(vorbis, "Fallback.OGA");
        Require(ogg.Title == "Tagged fixture" && ogg.Artist == "Артист" && ogg.Album == "Fixture album" &&
            !ogg.TitleFromFileName && ogg.Artwork.IsEmpty && vorbis.CanRead,
            "Ogg Vorbis tags, upper-case extension, rewind or stream ownership changed.");

        using var broken = new MemoryStream(new byte[8]);
        var invalidOgg = AudioMetadataReader.ReadDisplayTags(broken, "Damaged.ogg");
        Require(invalidOgg.Title == "Damaged" && invalidOgg.TitleFromFileName && broken.CanRead,
            "An unreadable Vorbis tag did not fall back.");

        using var forwardOnlyOgg = new ForwardOnlyStream(Convert.FromBase64String(TaggedVorbis));
        var skipped = AudioMetadataReader.ReadDisplayTags(forwardOnlyOgg, "Forward.ogg");
        Require(skipped.Title == "Forward" && skipped.TitleFromFileName,
            "Non-seekable Vorbis changed the prior fallback policy.");

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(fallback));
        Require(json.RootElement.GetProperty("Title").GetString() == "Fallback" &&
            !json.RootElement.TryGetProperty(nameof(TrackMetadata.TitleFromFileName), out _),
            "Public provenance must not change the existing metadata JSON shape.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Expect<OperationCanceledException>(() => AudioMetadataReader.ReadMp3AudioInfo(noTags, cancelled.Token));
        Expect<NotSupportedException>(() => AudioMetadataReader.ReadMp3AudioInfo(forwardOnly));
        Require(AudioMetadataReader.ReadMp3AudioInfo(noTags) is null && noTags.CanRead,
            "Empty source acquired phantom technical metadata or was disposed.");
        Console.WriteLine("OK: public ID3/Vorbis tags, filename fallback, malformed data, cancellation and ownership.");
    }

    private static byte[] CreateId3()
    {
        using var body = new MemoryStream();
        Frame("TIT2"u8, [3, .. "Song"u8]);
        Frame("TPE1"u8, [3, .. "Artist"u8]);
        Frame("TALB"u8, [3, .. "Album"u8]);
        Frame("APIC"u8, [0, .. "image/jpeg"u8, 0, 3, 0, 0xff, 0xd8, 0xff, 7]);
        return [.. "ID3"u8, 3, 0, 0, 0, 0, (byte)(body.Length >> 7), (byte)(body.Length & 127), .. body.ToArray()];

        void Frame(ReadOnlySpan<byte> id, ReadOnlySpan<byte> payload)
        {
            body.Write(id);
            body.Write([0, 0, 0, (byte)payload.Length, 0, 0]);
            body.Write(payload);
        }
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class ForwardOnlyStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
