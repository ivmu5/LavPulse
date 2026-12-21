using System.Buffers.Binary;
using System.Globalization;
using Laveyana.Audio.Analysis.Diagnostics;

internal static class DiagnosticsChecks
{
    // Independent Python trace_csv.pack and trace_blocks.write_csv fixtures, including an
    // implicit clock beyond the exact integer range of float64 and a two-block mixed table.
    private const string Legacy = "TFBUUgEAAQACAAAAAgAAAAEAAAAAACAA4AEAAAAAAAANAAAAZnJhbWUsbG93LG1pZAABAKsAAACqAACAqoAAAD5mNzWm2zd3ENc7BLlLXl5nPJsB0bW+XYDt1NOTusIX6A==";
    private const string Mixed = "TFBUUgIAAACFAAAAeyJuYW1lcyI6WyJmcmFtZSIsInNjb3JlLHdpdGggY29tbWEiLCJmZWF0dXJlIiwiY291bnQiLCJvbiJdLCJraW5kcyI6WyJpNjQiLCJmNjQiLCJmMzIiLCJpMzIiLCJib29sIl0sImNsb2NrIjpbMCw5MDA3MTk5MjU0NzQwOTkxLDJdfQEAAAARAAAAEAAAAJ59R4LbaCEWNteHkKdw5zaBxGdrjR55FArXJckFEktHeAFjYACDBiAJxowACRIBggEAAAARAAAAFwAAALPAvE7V4b132Q5NWLT/TWL0ldm6qz9VVuen7IOKsPfxeAFjZACBD/YMDAvs////X88AAB+0BYwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAAAAAAAAAgAAAAAAAADS3TVVyEeDxahJdeaM3/MPNg/cGepu0AV6CQQ6WWxiBQ==";
    private static readonly string[] Columns = ["frame", "low", "mid"];

    public static void Run()
    {
        CheckCompatibility();
        CheckRoundTripAndBounds();
        CheckCancellationAndInvalidInput();
        Console.WriteLine("OK: standalone LPTR v1/v2, mixed scalars, exact float32 bits, multi-block streaming, bounds and corruption checks.");
    }

    private static void CheckCompatibility()
    {
        var v1 = Convert.FromBase64String(Legacy);
        var lines = Restore(v1).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Require(lines.Length == 3 && lines[0] == "frame,low,mid", "Legacy trace header changed.");
        var first = lines[1].Split(',');
        var second = lines[2].Split(',');
        Require(first[0] == "9007199254740993" && second[0] == "9007199254741473" &&
            Bits(Parse(first[1])) == unchecked((int)0x80000000) && Bits(Parse(first[2])) == 0x00800000 &&
            Bits(Parse(second[1])) == 1 && Bits(Parse(second[2])) == 0x3eaaaaab,
            "Legacy LPTR changed coordinates or float bits.");

        var v2 = Convert.FromBase64String(Mixed);
        lines = Restore(v2).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Require(lines.Length == 3 && lines[0] == "frame,\"score,with comma\",feature,count,on" &&
            lines[1] == "9007199254740991,-0,-0,-2147483648,1" &&
            lines[2] == "9007199254740993,1.0000000000000002,1.25,2147483647,0",
            "Mixed-type LPTR changed scalar values, integer clock or CSV escaping.");
        foreach (var bytes in new[] { v1, v2 })
        {
            var damaged = (byte[])bytes.Clone();
            damaged[^1] ^= 1;
            Reject(() => Restore(damaged));
            Reject(() => Restore(bytes[..^1]));
            Reject(() => Restore([.. bytes, 42]));
        }
    }

    private static void CheckRoundTripAndBounds()
    {
        const int rows = 32770; // Two numeric columns, 32768 rows in the first block.
        const long start = 9007199254740993, hop = 480;
        static float Value(int row, int column) => ((row + column) % 4) switch
        { 0 => BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)),
          1 => float.Epsilon, 2 => float.MaxValue, _ => -0.125f };
        using var buffer = new MemoryStream();
        BlockTrace.WriteRegularFloat32(buffer, Columns, rows, start, hop, Value, default);
        byte[] binary = buffer.ToArray();
        int received = 0;
        using (var input = new NonSeekable(binary))
        {
            BlockTrace.ReadRegularFloat32(input, Columns, hop, (frame, values) =>
            {
                Require(frame == start + hop * received && values.Length == 2 &&
                    Bits(values[0]) == Bits(Value(received, 0)) && Bits(values[1]) == Bits(Value(received, 1)),
                    "Typed round trip lost a frame or float bit.");
                received++;
            }, rows, default);
            Require(input.CanRead, "Reader disposed caller's stream.");
        }
        Require(received == rows, "Multi-block trace dropped rows.");
        void Read(byte[] data, string[] columns, long step, int limit)
        {
            using var input = new NonSeekable(data);
            BlockTrace.ReadRegularFloat32(input, columns, step, (_, _) => { }, limit, default);
        }
        Reject(() => Read(binary, ["frame", "wrong", "mid"], hop, rows));
        Reject(() => Read(binary, Columns, hop + 1, rows));
        Reject(() => Read(binary, Columns, hop, rows - 1));
        var damaged = (byte[])binary.Clone();
        int firstBlock = 12 + BinaryPrimitives.ReadInt32LittleEndian(damaged.AsSpan(8, 4));
        damaged[firstBlock + 12] ^= 1; // Block digest, not only footer.
        Reject(() => Read(damaged, Columns, hop, rows));
        BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(firstBlock + 4, 4), int.MaxValue);
        Reject(() => Read(damaged, Columns, hop, rows));
        using var empty = new MemoryStream();
        BlockTrace.WriteRegularFloat32(empty, Columns, 0, 0, hop, (_, _) => throw new InvalidOperationException(), default);
        Require(Restore(empty.ToArray()) == "frame,low,mid\n", "Header-only table changed.");
        Read(empty.ToArray(), Columns, hop, 0);
    }

    private static void CheckCancellationAndInvalidInput()
    {
        using var buffer = new MemoryStream();
        void Write(string[] names, int rows = 1, long start = 0, long hop = 480) =>
            BlockTrace.WriteRegularFloat32(buffer, names, rows, start, hop, (_, _) => 0, default);
        Reject(() => Write(["frame", "frame"]));
        Reject(() => Write(["frame", ""]));
        Reject(() => Write(["frame", new string('x', 257)]));
        // Valid individual name lengths but an oversized escaped JSON schema.
        Reject(() => Write(Enumerable.Range(0, 512).Select(i => new string('あ', 250) + i).ToArray()));
        Reject(() => Write(Columns, 2, long.MaxValue, 1));
        Reject(() => Write(Columns, 1, 0, 0));
        Reject(() => Write(Enumerable.Range(0, 512).Select(i => "col" + i).ToArray(), int.MaxValue));
        Require(buffer.Length == 0, "Invalid writer arguments produced a partial header.");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try
        {
            BlockTrace.WriteRegularFloat32(buffer, Columns, 1, 0, 480, (_, _) => 0, cts.Token);
            throw new InvalidOperationException("Cancelled write succeeded.");
        }
        catch (OperationCanceledException) { }
        Require(buffer.Length == 0, "Cancelled write wrote a header.");
        using var input = new NonSeekable(Convert.FromBase64String(Mixed));
        using var output = new StringWriter();
        try
        {
            TraceCsv.Restore(input, output, cts.Token);
            throw new InvalidOperationException("Cancelled restore succeeded.");
        }
        catch (OperationCanceledException) { }
        Require(output.ToString().Length == 0, "Cancelled restore wrote CSV.");
        Reject(() => BlockTrace.WriteRegularFloat32(buffer, Columns, 1, 0, 480, (_, _) => float.NaN, default));
    }

    private static string Restore(byte[] bytes)
    {
        using var input = new NonSeekable(bytes);
        using var output = new StringWriter(CultureInfo.GetCultureInfo("fr-FR")) { NewLine = "\n" };
        TraceCsv.Restore(input, output);
        Require(input.CanRead, "Restore disposed caller's input.");
        return output.ToString();
    }

    private static float Parse(string value) => float.Parse(value, CultureInfo.InvariantCulture);
    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid trace was accepted.");
    }

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    private sealed class NonSeekable(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
