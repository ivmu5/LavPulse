using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class RhythmTemporalReplay
{
    internal static void Run(string weights, string features, string output)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Expected little-endian float data.");
        var model = RhythmTemporalObservations.Load(weights);
        Directory.CreateDirectory(output);
        foreach (string path in Directory.EnumerateFiles(features, "*.f32").Order(StringComparer.Ordinal))
        {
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
            model.Infer(input, estimates);
            double time = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocation = GC.GetAllocatedBytesForCurrentThread() - before;
            string name = Path.GetFileName(path);
            using var writer = new FileStream(Path.Combine(output, name),
                FileMode.CreateNew, FileAccess.Write, FileShare.None);
            writer.Write(MemoryMarshal.AsBytes(estimates.AsSpan()));
            Console.WriteLine(FormattableString.Invariant($"{name},{estimates.Length / 2},{time:F6},{allocation}"));
        }
    }
}
