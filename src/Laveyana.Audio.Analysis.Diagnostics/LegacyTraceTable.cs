using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Laveyana.Audio.Analysis.Diagnostics;

internal sealed class LegacyTraceTable(string header, int rows, int columns, long first, long step, byte[] payload)
{
    private const int MaxRows = 1_000_000, MaxColumns = 512, MaxCells = 16 * 1024 * 1024, MaxHeader = 8192;

    internal static LegacyTraceTable Read(Stream input, ReadOnlySpan<byte> prefix, CancellationToken token)
    {
        Span<byte> fixedHeader = stackalloc byte[36];
        prefix.CopyTo(fixedHeader);
        input.ReadExactly(fixedHeader[8..]);
        if (!fixedHeader[..4].SequenceEqual("LPTR"u8) ||
            BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader[4..]) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader[6..]) != 1)
            throw new InvalidDataException("Unsupported LPTR header.");

        int rows = BinaryPrimitives.ReadInt32LittleEndian(fixedHeader[8..]);
        int columns = BinaryPrimitives.ReadInt32LittleEndian(fixedHeader[12..]);
        long first = BinaryPrimitives.ReadInt64LittleEndian(fixedHeader[16..]);
        long step = BinaryPrimitives.ReadInt64LittleEndian(fixedHeader[24..]);
        int headerLength = BinaryPrimitives.ReadInt32LittleEndian(fixedHeader[32..]);
        if (headerLength is < 1 or > MaxHeader || rows is < 0 or > MaxRows || columns is < 1 or > MaxColumns ||
            (long)rows * columns > MaxCells || first < 0 || step < 0 ||
            (rows < 2 && step != 0) || (rows >= 2 && (step == 0 || step > (long.MaxValue - first) / (rows - 1))))
            throw new InvalidDataException("Invalid trace dimensions or coordinates.");

        var headerBytes = new byte[headerLength];
        input.ReadExactly(headerBytes);
        var header = new UTF8Encoding(false, true).GetString(headerBytes);
        var fields = header.Split(',');
        if (fields.Length != columns + 1 || fields[0] is not ("frame" or "window") || header.Contains('\r') || header.Contains('\n'))
            throw new InvalidDataException("Invalid CSV column header.");

        int cells = rows * columns;
        var payload = new byte[cells * 4];
        input.ReadExactly(payload);
        Span<byte> storedDigest = stackalloc byte[32];
        input.ReadExactly(storedDigest);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(fixedHeader);
        sha.AppendData(headerBytes);
        sha.AppendData(payload);
        if (!sha.GetHashAndReset().AsSpan().SequenceEqual(storedDigest) || input.ReadByte() != -1)
            throw new InvalidDataException("Invalid trace checksum or trailing bytes.");

        for (int i = 0; i < cells; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (!float.IsFinite(ValueAt(payload, cells, i)))
                throw new InvalidDataException("Nonfinite float32 trace value.");
        }
        return new(header, rows, columns, first, step, payload);
    }

    internal void WriteCsv(TextWriter output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        output.WriteLine(header);
        var line = new StringBuilder();
        int cells = rows * columns;
        for (int row = 0; row < rows; row++)
        {
            if ((row & 4095) == 0) token.ThrowIfCancellationRequested();
            line.Clear();
            line.Append(CultureInfo.InvariantCulture, $"{first + step * row}");
            for (int column = 0; column < columns; column++)
                line.Append(CultureInfo.InvariantCulture, $",{ValueAt(payload, cells, column * rows + row):R}");
            output.WriteLine(line.ToString());
        }
    }

    private static float ValueAt(byte[] payload, int cells, int index) =>
        BitConverter.Int32BitsToSingle(payload[index] | (payload[index + cells] << 8) |
            (payload[index + 2 * cells] << 16) | (payload[index + 3 * cells] << 24));
}
