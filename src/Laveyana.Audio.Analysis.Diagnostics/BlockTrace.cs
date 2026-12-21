using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Laveyana.Audio.Analysis.Diagnostics;

public static partial class BlockTrace
{
    private const int MaximumBytes = 4 * 1024 * 1024;
    private const long MaximumTotal = 16L * 1024 * 1024 * 1024;
    private const int SchemaLimit = 65536;

    public delegate void FloatRow(long frame, ReadOnlySpan<float> values);

    internal static void RestoreVersion2(Stream input, TextWriter output, ReadOnlySpan<byte> prefix, CancellationToken token) =>
        Read(input, output, null, 0, null, int.MaxValue, token, prefix);

    /// <summary>Reads a regular frame clock plus float32 columns. The callback span is borrowed
    /// until the callback returns. The footer is validated only after all callbacks complete.</summary>
    public static void ReadRegularFloat32(Stream input, string[] header, long hop, FloatRow row,
        int maxRows, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hop);
        ArgumentOutOfRangeException.ThrowIfNegative(maxRows);
        Read(input, null, header, hop, row, maxRows, token);
    }

    private static void Read(Stream input, TextWriter? output, string[]? expectedHeader, long hop,
        FloatRow? rowReader, int maxRows, CancellationToken token, ReadOnlySpan<byte> magic = default)
    {
        token.ThrowIfCancellationRequested();
        Span<byte> header = stackalloc byte[12];
        if (magic.IsEmpty) input.ReadExactly(header);
        else
        {
            magic.CopyTo(header);
            input.ReadExactly(header[8..]);
        }
        int schemaSize = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        if (!header[..8].SequenceEqual("LPTR\u0002\0\0\0"u8) || schemaSize is < 1 or > SchemaLimit)
            throw new InvalidDataException("Unsupported LPTR block header.");

        byte[] metadata = new byte[schemaSize];
        input.ReadExactly(metadata);
        using var doc = JsonDocument.Parse(metadata);
        var schema = doc.RootElement;
        if (schema.ValueKind != JsonValueKind.Object || schema.EnumerateObject().Count() != 3)
            throw new InvalidDataException("Invalid schema fields.");
        if (schema.GetProperty("names").GetArrayLength() is < 1 or > 512)
            throw new InvalidDataException("Invalid column count.");
        string[] names = schema.GetProperty("names").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        if (schema.GetProperty("kinds").GetArrayLength() != names.Length ||
            names.Any(name => name.Length is < 1 or > 256) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new InvalidDataException("Invalid trace columns.");
        string[] types = schema.GetProperty("kinds").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        int[] widths = types.Select(type => type switch
        {
            "f64" or "i64" => 8, "f32" or "i32" => 4, "bool" => 1,
            _ => throw new InvalidDataException("Unsupported column type.")
        }).ToArray();
        var clock = schema.GetProperty("clock");
        int clockIndex = -1;
        long first = 0, step = 0;
        if (clock.ValueKind != JsonValueKind.Null)
        {
            if (clock.GetArrayLength() != 3)
                throw new InvalidDataException("Invalid clock dimensions.");
            clockIndex = clock[0].GetInt32();
            first = clock[1].GetInt64();
            step = clock[2].GetInt64();
            if ((uint)clockIndex >= names.Length || types[clockIndex] is not ("i32" or "i64") || step <= 0 ||
                (types[clockIndex] == "i32" && (first < int.MinValue || first > int.MaxValue)))
                throw new InvalidDataException("Invalid regular clock.");
            widths[clockIndex] = 0;
        }
        int stride = widths.Sum();
        if (stride == 0) throw new InvalidDataException("The trace has no stored columns.");
        if (rowReader is not null && (!names.AsSpan().SequenceEqual(expectedHeader) ||
            clockIndex != 0 || first < 0 || step != hop || types[0] != "i64" || types.Skip(1).Any(t => t != "f32")))
            throw new InvalidDataException("Unexpected typed trace schema.");
        output?.WriteLine(string.Join(',', names.Select(EscapeCsv)));
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var blockDigest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(metadata);

        byte[] raw = [], compressed = [];
        Span<byte> prefix = stackalloc byte[44];
        Span<byte> checksum = stackalloc byte[32];
        Span<byte> cell = stackalloc byte[8];
        Span<float> values = stackalloc float[widths.Length - 1];
        long blocks = 0, rows = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(prefix);
            int count = BinaryPrimitives.ReadInt32LittleEndian(prefix);
            int rawSize = BinaryPrimitives.ReadInt32LittleEndian(prefix[4..]);
            int stored = BinaryPrimitives.ReadInt32LittleEndian(prefix[8..]);
            if (prefix.IndexOfAnyExcept((byte)0) == -1)
            {
                Span<byte> footer = stackalloc byte[48];
                input.ReadExactly(footer);
                digest.GetHashAndReset(checksum);
                if (BinaryPrimitives.ReadInt64LittleEndian(footer) != blocks ||
                    BinaryPrimitives.ReadInt64LittleEndian(footer[8..]) != rows ||
                    !checksum.SequenceEqual(footer[16..]) || input.ReadByte() != -1)
                    throw new InvalidDataException("Invalid LPTR footer.");
                return;
            }
            if (count <= 0 || rawSize != (long)count * stride || rawSize > MaximumBytes ||
                stored is <= 0 or > MaximumBytes + SchemaLimit || rows + count > maxRows ||
                (rows + count) * stride > MaximumTotal)
                throw new InvalidDataException("Invalid LPTR block dimensions.");
            if (clockIndex >= 0)
                _ = Coordinate(rows + count - 1);
            if (compressed.Length < stored) compressed = new byte[stored];
            if (raw.Length < rawSize) raw = new byte[rawSize];
            input.ReadExactly(compressed.AsSpan(0, stored));
            using (var packed = new MemoryStream(compressed, 0, stored, false))
            using (var inflater = new ZLibStream(packed, CompressionMode.Decompress))
            {
                inflater.ReadExactly(raw.AsSpan(0, rawSize));
                if (inflater.ReadByte() != -1) throw new InvalidDataException("Oversized LPTR block payload.");
            }
            blockDigest.AppendData(prefix[..12]);
            blockDigest.AppendData(raw.AsSpan(0, rawSize));
            blockDigest.GetHashAndReset(checksum);
            if (!checksum.SequenceEqual(prefix[12..])) throw new InvalidDataException("Invalid LPTR block checksum.");
            digest.AppendData(checksum);
            for (int row = 0; row < count; row++)
            {
                if ((row & 4095) == 0) token.ThrowIfCancellationRequested();
                int offset = 0;
                for (int column = 0; column < widths.Length; column++)
                {
                    if (column != 0) output?.Write(',');
                    int width = widths[column];
                    for (int index = 0; index < width; index++)
                        cell[index] = raw[offset + index * count + row];
                    if (output is not null)
                        WriteValue(output, types[column], width, cell, width == 0 ? Coordinate(rows + row) : 0);
                    else if (column != 0)
                    {
                        float value = BinaryPrimitives.ReadSingleLittleEndian(cell);
                        if (!float.IsFinite(value)) throw new InvalidDataException("Non-finite float32.");
                        values[column - 1] = value;
                    }
                    offset += width * count;
                }
                if (rowReader is not null) rowReader(Coordinate(rows + row), values);
                else output!.WriteLine();
            }
            blocks++;
            rows += count;
        }

        long Coordinate(long row)
        {
            Int128 value = first + (Int128)row * step;
            if (value < long.MinValue || value > long.MaxValue ||
                (types[clockIndex] == "i32" && (value < int.MinValue || value > int.MaxValue)))
                throw new InvalidDataException("Regular clock exceeds the declared type.");
            return (long)value;
        }
    }

    private static string EscapeCsv(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";

    private static void WriteValue(TextWriter output, string type, int width, ReadOnlySpan<byte> cell, long clockValue)
    {
        // All supported scalar representations fit comfortably in this buffer.
        Span<char> formatted = stackalloc char[32];
        int count;
        var culture = CultureInfo.InvariantCulture;
        bool ok;
        if (width == 0)
            ok = clockValue.TryFormat(formatted, out count, provider: culture);
        else if (type == "i32")
            ok = BinaryPrimitives.ReadInt32LittleEndian(cell).TryFormat(formatted, out count, provider: culture);
        else if (type == "i64")
            ok = BinaryPrimitives.ReadInt64LittleEndian(cell).TryFormat(formatted, out count, provider: culture);
        else if (type == "f32")
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(cell);
            if (!float.IsFinite(value)) throw new InvalidDataException("Non-finite float32.");
            ok = value.TryFormat(formatted, out count, "R", culture);
        }
        else if (type == "f64")
        {
            double value = BinaryPrimitives.ReadDoubleLittleEndian(cell);
            if (!double.IsFinite(value)) throw new InvalidDataException("Non-finite float64.");
            ok = value.TryFormat(formatted, out count, "R", culture);
        }
        else
        {
            if (cell[0] > 1) throw new InvalidDataException("Invalid boolean encoding.");
            output.Write(cell[0] == 1 ? '1' : '0');
            return;
        }
        if (!ok) throw new InvalidDataException("Trace value cannot be formatted.");
        output.Write(formatted[..count]);
    }
}
