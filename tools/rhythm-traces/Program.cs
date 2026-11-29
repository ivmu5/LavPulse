using Laveyana.Audio.Playback;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

string? temporary = null;
if (args.Length != 2)
{
    Console.Error.WriteLine("Usage — LavPulse.TraceCsv input.lptr output.csv");
    return 2;
}
using var stop = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
Console.CancelKeyPress += cancel;
try
{
    using var source = File.OpenRead(args[0]);
    Span<byte> prefix = stackalloc byte[8];
    source.ReadExactly(prefix);
    source.Position = 0;
    string outputPath = Path.GetFullPath(args[1]);
    temporary = Path.Combine(Path.GetDirectoryName(outputPath)!, $".lavpulse-{Guid.NewGuid():N}.csv");
    using (var output = new StreamWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write)))
    {
        if (prefix.SequenceEqual("LPTR\u0002\0\0\0"u8)) BlockTrace.Restore(source, output, stop.Token);
        else TraceTable.Read(source).WriteCsv(output);
    }
    stop.Token.ThrowIfCancellationRequested();
    File.Move(temporary, outputPath);
    temporary = null;
    return 0;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
catch (Exception error) when (error is IOException or InvalidDataException or DecoderFallbackException or System.Text.Json.JsonException or FormatException
                              or KeyNotFoundException or InvalidOperationException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancel;
    if (temporary is not null) File.Delete(temporary);
}

internal sealed class TraceTable(string header, int rows, int columns, long first, long step, byte[] payload)
{
    private const int MaxRows = 1_000_000, MaxColumns = 512, MaxCells = 16 * 1024 * 1024, MaxHeader = 8192;

    internal static TraceTable Read(Stream input)
    {
        Span<byte> fixedHeader = stackalloc byte[36];
        input.ReadExactly(fixedHeader);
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
            if (!float.IsFinite(ValueAt(payload, cells, i)))
                throw new InvalidDataException("Nonfinite float32 trace value.");
        return new(header, rows, columns, first, step, payload);
    }

    internal void WriteCsv(TextWriter output)
    {
        output.WriteLine(header);
        var line = new StringBuilder();
        int cells = rows * columns;
        for (int row = 0; row < rows; row++)
        {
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
