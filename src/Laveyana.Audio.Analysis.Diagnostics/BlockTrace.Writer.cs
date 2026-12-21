using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Laveyana.Audio.Analysis.Diagnostics;

public static partial class BlockTrace
{
    /// <summary>Writes LPTR v2 with a regular implicit i64 frame clock and finite float32 columns.
    /// Callbacks are invoked by column in bounded blocks; streams remain open.</summary>
    public static void WriteRegularFloat32(Stream output, string[] names, int rows, long start, long hop,
        Func<int, int, float> sample, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(sample);
        token.ThrowIfCancellationRequested();
        if (names.Length is < 2 or > 512 || start < 0 || hop <= 0 || rows < 0 ||
            names.Any(name => string.IsNullOrEmpty(name) || name.Length > 256) ||
            names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
            (long)rows * (names.Length - 1) * sizeof(float) > MaximumTotal ||
            (rows > 1 && hop > (long.MaxValue - start) / (rows - 1)))
            throw new InvalidDataException("Invalid typed trace dimensions.");

        using var schema = new MemoryStream();
        using (var json = new Utf8JsonWriter(schema))
        {
            json.WriteStartObject();
            json.WriteStartArray("names");
            foreach (string name in names) json.WriteStringValue(name);
            json.WriteEndArray();
            json.WriteStartArray("kinds");
            json.WriteStringValue("i64");
            for (int i = 1; i < names.Length; i++) json.WriteStringValue("f32");
            json.WriteEndArray();
            json.WriteStartArray("clock");
            json.WriteNumberValue(0);
            json.WriteNumberValue(start);
            json.WriteNumberValue(hop);
            json.WriteEndArray();
            json.WriteEndObject();
        }

        if (schema.Length > SchemaLimit) throw new InvalidDataException("Typed trace schema exceeds the size limit.");
        var metadata = schema.GetBuffer().AsSpan(0, (int)schema.Length);
        Span<byte> header = stackalloc byte[12];
        "LPTR\u0002\0\0\0"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], metadata.Length);
        output.Write(header);
        output.Write(metadata);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var blockDigest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(metadata);

        int columns = names.Length - 1;
        int rowsPerBlock = (256 * 1024) / (columns * sizeof(float));
        byte[] raw = new byte[Math.Min(rows, rowsPerBlock) * columns * sizeof(float)];
        using var packed = new MemoryStream(raw.Length);
        Span<byte> entry = stackalloc byte[44];
        long blocks = 0;
        for (int offset = 0; offset < rows;)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(rows - offset, rowsPerBlock);
            var block = raw.AsSpan(0, count * columns * sizeof(float));
            for (int column = 0; column < columns; column++)
            {
                int begin = column * count * sizeof(float);
                for (int row = 0; row < count; row++)
                {
                    if ((row & 4095) == 0) token.ThrowIfCancellationRequested();
                    float number = sample(offset + row, column);
                    if (!float.IsFinite(number)) throw new InvalidDataException("Non-finite trace sample.");
                    int bits = BitConverter.SingleToInt32Bits(number);
                    for (int plane = 0; plane < sizeof(float); plane++)
                        block[begin + plane * count + row] = (byte)(bits >> (plane * 8));
                }
            }
            packed.Position = 0;
            packed.SetLength(0);
            using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(block);
            BinaryPrimitives.WriteInt32LittleEndian(entry, count);
            BinaryPrimitives.WriteInt32LittleEndian(entry[4..], block.Length);
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], (int)packed.Length);
            blockDigest.AppendData(entry[..12]);
            blockDigest.AppendData(block);
            blockDigest.GetHashAndReset(entry[12..]);
            digest.AppendData(entry[12..]);
            output.Write(entry);
            output.Write(packed.GetBuffer().AsSpan(0, (int)packed.Length));
            blocks++;
            offset += count;
        }

        token.ThrowIfCancellationRequested();
        entry.Clear();
        output.Write(entry);
        Span<byte> footer = stackalloc byte[48];
        BinaryPrimitives.WriteInt64LittleEndian(footer, blocks);
        BinaryPrimitives.WriteInt64LittleEndian(footer[8..], rows);
        digest.GetHashAndReset(footer[16..]);
        output.Write(footer);
    }
}
