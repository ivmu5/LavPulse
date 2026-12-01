using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class RhythmTemporalReplay
{
    internal static void Run(string weights, string features, string output, bool decode = false)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Expected little-endian float data.");
        var model = RhythmTemporalObservations.Load(weights);
        Directory.CreateDirectory(output);
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += handler;
        try { Replay(model, features, output, decode, cts.Token); }
        finally { Console.CancelKeyPress -= handler; }
    }

    private static void Replay(RhythmTemporalObservations model, string features, string output, bool decode,
        CancellationToken token)
    {
        foreach (string path in Directory.EnumerateFiles(features, "*.f32").Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(path);
            const int frameBytes = RhythmTemporalObservations.InputChannels * sizeof(float);
            if (stream.Length == 0 || stream.Length % frameBytes != 0 || stream.Length / frameBytes > 1_000_000)
                throw new InvalidDataException("Unexpected observation feature size.");
            var input = new float[checked((int)stream.Length / sizeof(float))];
            stream.ReadExactly(MemoryMarshal.AsBytes(input.AsSpan()));
            if (input.Any(value => !float.IsFinite(value) || value < 0 || value > 1))
                throw new InvalidDataException("Expected finite, normalized acoustic features.");
            var estimates = new float[input.Length / RhythmTemporalObservations.InputChannels *
                RhythmTemporalObservations.OutputChannels];
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            model.Infer(input, estimates, token: token);
            double time = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocation = GC.GetAllocatedBytesForCurrentThread() - before;
            string name = Path.GetFileName(path);
            using (var writer = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                writer.Write(MemoryMarshal.AsBytes(estimates.AsSpan()));
            if (!decode)
            {
                Console.WriteLine(FormattableString.Invariant($"{name},{estimates.Length / 2},{time:F6},{allocation}"));
                continue;
            }
            var signal = new float[estimates.Length / 2];
            for (int i = 0; i < signal.Length; i++) signal[i] = estimates[i * 2];
            string guideFile = Path.ChangeExtension(path, ".guide");
            using var guide = File.OpenRead(guideFile);
            if (guide.Length < sizeof(long) || guide.Length % sizeof(long) != 0 || guide.Length > 8_000_008)
                throw new InvalidDataException("Invalid guide file size.");
            var guideData = new long[guide.Length / sizeof(long)];
            guide.ReadExactly(MemoryMarshal.AsBytes(guideData.AsSpan()));
            long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            long[] grid = RhythmSequenceGrid.Decode(signal, guideData.AsSpan(1), guideData[0], token);
            double decodeTime = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long decodeBytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
            using var gridWriter = new FileStream(Path.Combine(output, Path.ChangeExtension(name, ".grid")),
                FileMode.CreateNew, FileAccess.Write, FileShare.None);
            gridWriter.Write(MemoryMarshal.AsBytes(grid.AsSpan()));
            Console.WriteLine(FormattableString.Invariant($"{name},{signal.Length},{time:F6},{allocation},{decodeTime:F6},{decodeBytes},{grid.Length}"));
        }
        if (decode)
        {
            token.ThrowIfCancellationRequested();
            File.WriteAllText(Path.Combine(output, "grid-format.json"),
                """{"schema":"lavpulse-sequence-grid-v1","pcmRate":48000,"featureHop":480,"byteOrder":"little-endian","coordinateType":"int64"}""");
        }
    }
}
