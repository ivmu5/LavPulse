using Laveyana.Audio.Metadata;
using Laveyana.Audio.Playback;

internal static partial class MetadataChecks
{
    /// <summary>Verifies bitrate and mode are read from the audio frames even with misleading tag or seek-table bytes.</summary>
    internal static void CheckMp3AudioInfo()
    {
        using var source = new MemoryStream();
        // The tag contains two complete-looking 128 kbps Stereo frames.
        source.Write("ID3"u8);
        source.Write([4, 0, 0x10, 0, 0, 6, 66]);
        source.Write(CreateFrame(417, 0xfb, 0x90, 0x00));
        source.Write(CreateFrame(417, 0xfb, 0x90, 0x00));
        source.Write(new byte[10]); // ID3v2.4 footer.

        byte[] seekFrame = CreateFrame(626, 0xfb, 0xb0, 0x00);
        "Xing"u8.CopyTo(seekFrame.AsSpan(36));
        source.Write(seekFrame);
        source.Write(CreateFrame(417, 0xfb, 0x90, 0x40)); // 128 kbps Joint Stereo.
        source.Write(CreateFrame(731, 0xfb, 0xc0, 0x40)); // 224 kbps Joint Stereo.
        var vbr = AudioMetadataReader.ReadMp3AudioInfo(source, CancellationToken.None);
        Require(vbr == new TrackAudioInfo("MP3", 44100, 176, true, TrackChannelMode.JointStereo), "Invalid VBR audio properties.");

        source.SetLength(0);
        source.Write(CreateFrame(144, 0xe3, 0x28, 0xc0));
        source.Write(CreateFrame(144, 0xe3, 0x28, 0xc0));
        var mono = AudioMetadataReader.ReadMp3AudioInfo(source, CancellationToken.None);
        Require(mono == new TrackAudioInfo("MP3", 8000, 16, false, TrackChannelMode.Mono), "Invalid low-rate mono audio properties.");

        source.SetLength(0);
        source.Write(CreateFrame(417, 0xfb, 0x00, 0x00));
        source.Write(CreateFrame(418, 0xfb, 0x02, 0x00));
        source.Write(CreateFrame(417, 0xfb, 0x00, 0x00));
        var freeFormat = AudioMetadataReader.ReadMp3AudioInfo(source, CancellationToken.None);
        Require(freeFormat == new TrackAudioInfo("MP3", 44100, 128, false, TrackChannelMode.Stereo), "Invalid free-format MP3 properties.");

        using var manyFrames = new CountingMemoryStream();
        byte[] frame = CreateFrame(417, 0xfb, 0x90, 0x00);
        for (int i = 0; i < 1000; i++) manyFrames.Write(frame);
        manyFrames.Write(frame.AsSpan(0, 7)); // The final header has no complete frame.
        var buffered = AudioMetadataReader.ReadMp3AudioInfo(manyFrames, CancellationToken.None);
        Require(buffered == new TrackAudioInfo("MP3", 44100, 128, false, TrackChannelMode.Stereo) &&
            manyFrames.Position == 417_004 && manyFrames.Seeks < 25,
            "MP3 properties changed across read-ahead windows or still seek frame by frame.");
        Console.WriteLine($"OK: MP3 properties across read-ahead windows ({manyFrames.Seeks} seeks for 1,000 frames).");

        static byte[] CreateFrame(int length, byte versionLayer, byte rate, byte channel)
        {
            var bytes = new byte[length];
            bytes[0] = 0xff;
            bytes[1] = versionLayer;
            bytes[2] = rate;
            bytes[3] = channel;
            return bytes;
        }
    }

    private sealed class CountingMemoryStream : MemoryStream
    {
        public int Seeks { get; private set; }
        public override long Position
        {
            get => base.Position;
            set
            {
                Seeks++;
                base.Position = value;
            }
        }
    }

    internal static void CheckMp3ArtworkSelection()
    {
        foreach (byte version in new byte[] { 3, 4 })
        {
            using var body = new MemoryStream();
            WriteFrame("TIT2"u8, [1, 0xfe, 0xff, 0, (byte)'A']);
            WriteFrame("TALB"u8, [3, .. "Album title"u8]);
            WriteFrame("APIC"u8, Picture(0, 11));
            WriteFrame("APIC"u8, Picture(3, 22));
            WriteFrame("APIC"u8, Picture(0, 33));
            WriteFrame("APIC"u8, Picture(3, 44));

            using var stream = new MemoryStream();
            stream.Write("ID3"u8);
            stream.Write([version, 0, 0, 0, 0, (byte)(body.Length >> 7), (byte)(body.Length & 127)]);
            body.WriteTo(stream);
            stream.Position = 0;
            var tags = Mp3Tags.Read(stream);
            Require(tags.Title == "A" && tags.Album == "Album title" && tags.Artwork is { Length: 4 } image && image[^1] == 44,
                "ID3 must retain the album and final front cover, and decode big-endian text.");
            stream.SetLength(stream.Length - 1);
            stream.Position = 0;
            Require(Mp3Tags.Read(stream) == new Mp3Tags(), "A truncated tag published partial metadata.");

            static byte[] Picture(byte type, byte marker) =>
                [0, .. "image/jpeg"u8, 0, type, 0, 0xff, 0xd8, 0xff, marker];

            void WriteFrame(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
            {
                body.Write(name);
                // These frame sizes fit in a single byte for both ID3 size encodings.
                body.Write([0, 0, 0, (byte)data.Length, 0, 0]);
                body.Write(data);
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
