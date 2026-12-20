using System.Numerics;
using System.Text.Json;
using Laveyana.Audio.Analysis.Waveform;
using Laveyana.Audio.Playback;

internal static class WaveformChecks
{
    internal const int Rate = 48000;

    internal static float[] CreateFixture()
    {
        var pcm = new float[(5 * (Rate / 25) + 137) * 2];
        for (int i = 0; i < pcm.Length / 2; i++)
        {
            pcm[2 * i] = .7f * MathF.Sin(i * .05f);
            pcm[2 * i + 1] = .5f * MathF.Sin(i * 1.33f);
        }
        pcm[0] = float.NaN;
        pcm[1] = -2f;
        pcm[3840] = float.PositiveInfinity;
        pcm[^1] = 3f;
        return pcm;
    }

    internal static void Run()
    {
        float[] pcm = CreateFixture();
        var full = new StreamingWaveformAnalyzer(Rate);
        full.Add(pcm);
        var expected = full.Finish();
        Require(expected.TotalFrames == pcm.Length / 2 && expected.FramesPerPoint == 1920 &&
            expected.Points.Count == 6 && expected.Points[0].Peak == 1 && expected.Points[^1].Peak == 1,
            "The waveform lost a partial point, channel or malformed PCM normalization.");
        Require(expected.Points.SequenceEqual(LegacyFixture(pcm)), "Waveform filter arithmetic changed.");
        var chunked = new StreamingWaveformAnalyzer(Rate);
        for (int i = 0; i < pcm.Length; i += 246)
            chunked.Add(pcm.AsSpan(i, Math.Min(246, pcm.Length - i)));
        var actual = chunked.Finish();
        Require(actual.TotalFrames == expected.TotalFrames && actual.FramesPerPoint == expected.FramesPerPoint &&
            actual.Points.SequenceEqual(expected.Points) && ReferenceEquals(actual, chunked.Finish()),
            "Chunk boundaries or repeated finalization changed the envelope.");
        Expect<InvalidOperationException>(() => chunked.Add([0, 0]));
        var empty = new StreamingWaveformAnalyzer(Rate);
        Expect<ArgumentException>(() => empty.Add([1]));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Expect<OperationCanceledException>(() => empty.Add([], cancelled.Token));
        Require(empty.Finish() is { TotalFrames: 0, Points.Count: 0 }, "Empty input invented a waveform point.");

        CheckCompaction(8192, 2, 4096);
        CheckCompaction(16385, 4, 4097);
        CheckPcm16();
        var restored = JsonSerializer.Deserialize<WaveformPoint>(JsonSerializer.Serialize(expected.Points[0]));
        Require(restored == expected.Points[0], "Waveform point JSON changed.");
        Console.WriteLine("OK: standalone waveform parity, chunking, PCM16, partial intervals, compaction and JSON.");
    }

    // Fixed short fixture reference uses the prior one-pole update order.
    // The production accumulator is not called by this reference.
    private static List<WaveformPoint> LegacyFixture(float[] pcm)
    {
        float bass = 1 - MathF.Exp(-MathF.Tau * 220 / Rate);
        float treble = 1 - MathF.Exp(-MathF.Tau * 2400 / Rate);
        float ll = 0, lm = 0, rl = 0, rm = 0;
        var points = new List<WaveformPoint>();
        Vector4 peak = Vector4.Zero;
        for (int frame = 0; frame < pcm.Length / 2; frame++)
        {
            var left = Measure(pcm[2 * frame], ref ll, ref lm);
            var right = Measure(pcm[2 * frame + 1], ref rl, ref rm);
            peak = Vector4.Max(peak, Vector4.Max(left, right));
            if ((frame + 1) % 1920 == 0 || frame + 1 == pcm.Length / 2)
            {
                points.Add(new WaveformPoint(peak.X, peak.Y, peak.Z, peak.W));
                peak = Vector4.Zero;
            }
        }
        return points;

        Vector4 Measure(float sample, ref float low, ref float lowAndMid)
        {
            sample = float.IsFinite(sample) ? Math.Clamp(sample, -1, 1) : 0;
            low += bass * (sample - low);
            lowAndMid += treble * (sample - lowAndMid);
            return Vector4.Abs(new Vector4(sample, low, lowAndMid - low, sample - lowAndMid));
        }
    }

    private static void CheckCompaction(int total, int width, int expectedCount)
    {
        var builder = new WaveformEnvelopeBuilder(25);
        var frames = Enumerable.Range(0, total)
            .Select(i => new Vector4(i % 251 / 250f, i % 107 / 106f, i % 17 / 16f, i % 3 / 2f)).ToArray();
        int offset = 0;
        while (offset < frames.Length)
        {
            int count = Math.Min(frames.Length - offset, builder.FramesRemaining);
            builder.AppendPeak(Max(frames.AsSpan(offset, count)), count);
            offset += count;
        }
        var result = builder.Finish();
        Require(result.TotalFrames == total && result.FramesPerPoint == width && result.Points.Count == expectedCount,
            "Compaction changed the frame axis or point budget.");
        for (int i = 0; i < result.Points.Count; i++)
        {
            int start = i * width;
            var peak = Max(frames.AsSpan(start, Math.Min(width, total - start)));
            Require(result.Points[i] == new WaveformPoint(peak.X, peak.Y, peak.Z, peak.W),
                "Compaction lost a component-wise peak.");
        }
        Expect<InvalidOperationException>(() => builder.AppendPeak(Vector4.Zero, 1));
    }

    private static Vector4 Max(ReadOnlySpan<Vector4> frames)
    {
        Vector4 peak = Vector4.Zero;
        foreach (var frame in frames) peak = Vector4.Max(peak, frame);
        return peak;
    }

    private static void CheckPcm16()
    {
        var detail = new WaveformBandFilter(Rate);
        var manual = new WaveformBandFilter(Rate);
        short[] warmup = [short.MinValue, 0, 0, short.MaxValue, 12000, -16000];
        short[] block = [0, -8192, 0, 0, 4096, 0, 24576, -32768];
        detail.MeasurePcm16(warmup);
        for (int i = 0; i < warmup.Length; i += 2)
            manual.Process(warmup[i] / 32768f, warmup[i + 1] / 32768f);
        Vector4 peak = Vector4.Zero;
        for (int i = 0; i < block.Length; i += 2)
            peak = Vector4.Max(peak, manual.Process(block[i] / 32768f, block[i + 1] / 32768f));
        Require(detail.MeasurePcm16(block) == new WaveformPoint(peak.X, peak.Y, peak.Z, peak.W),
            "PCM16 detail measurement discarded the warmup or changed sample scaling.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
