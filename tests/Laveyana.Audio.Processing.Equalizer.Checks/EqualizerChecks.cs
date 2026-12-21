using Laveyana.Audio;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Processing.Equalizer;

internal static class EqualizerChecks
{
    private const int Rate = CanonicalPcmFormat.SampleRate;
    private const int RampFrames = Rate / 100;
    private const float Level = .125f;

    public static void Run()
    {
        CheckSettings();
        CheckResponse();
        CheckRampAndReset();
        CheckFrameBounds();
        CheckRenderAllocation();
        Console.WriteLine("OK: standalone all-band equalizer response, stereo isolation, transitions, bounds and zero managed render allocations.");
    }

    private static void CheckSettings()
    {
        Require(EqualizerSettings.Frequencies.SequenceEqual([60,170,310,600,1000,3000,6000,12000,14000,16000]),
            "Equalizer band centers changed.");
        var flat = EqualizerSettings.Flat;
        var adjusted = flat.WithGain(0, 100).WithGain(1, -100).WithOutputGain(6).WithEnabled(true);
        Require(adjusted.Enabled && adjusted.GainAt(0) == 12 && adjusted.GainAt(1) == -12 &&
            adjusted.OutputGainDb == 6 && !flat.Enabled && flat.OutputGainDb == 0 &&
            Enumerable.Range(0, EqualizerSettings.Frequencies.Count).All(i => flat.GainAt(i) == 0),
            "Settings mutated a previous snapshot or exceeded their limits.");
        Require(adjusted.WithGain(0, double.NaN).GainAt(0) == 0 &&
            adjusted.WithOutputGain(double.PositiveInfinity).OutputGainDb == 0 &&
            ReferenceEquals(adjusted, adjusted.WithGain(0, 12)) &&
            ReferenceEquals(adjusted, adjusted.WithEnabled(true)), "Settings did not normalize or reuse unchanged gains.");
        try { adjusted.WithGain(-1, 0); throw new InvalidOperationException("Invalid band accepted."); }
        catch (ArgumentOutOfRangeException) { }
    }

    private static void CheckResponse()
    {
        var flat = EqualizerSettings.Flat;
        for (int band = 0; band < EqualizerSettings.Frequencies.Count; band++)
        {
            int frequency = EqualizerSettings.Frequencies[band];
            double dry = Measure(frequency, flat);
            double up = Measure(frequency, flat.WithGain(band, 12).WithEnabled(true));
            double down = Measure(frequency, flat.WithGain(band, -12).WithEnabled(true));
            Require(Math.Abs(up / dry - Math.Pow(10, 12d / 20)) < .04 &&
                Math.Abs(down / dry - Math.Pow(10, -12d / 20)) < .015,
                "Center-frequency response differs from the requested band gain: " + frequency);
        }
        double baseline = Measure(1000, flat);
        Require(Measure(1000, flat.WithOutputGain(12).WithGain(4, 12)) == baseline,
            "Disabled EQ still changes samples.");
        Require(Math.Abs(Measure(1000, flat.WithOutputGain(6).WithEnabled(true)) / baseline - Math.Pow(10, .3)) < .001,
            "Master gain differs from the requested value.");
        var highBand = flat.WithEnabled(true).WithGain(9, 12);
        Require(Measure(1000, highBand, 22050) == Measure(1000, flat, 22050),
            "A band above Nyquist was processed.");
    }

    private static double Measure(int frequency, EqualizerSettings settings, int rate = Rate)
    {
        var tone = new ToneSource(frequency, rate);
        var eq = new MasterEqualizerSource(tone);
        eq.Configure(settings);
        eq.Reset();
        var block = new float[480 * 2];
        double sum = 0;
        int count = 0;
        for (int i = 0; i < 100; i++)
        {
            Require(eq.Read(block) == 480, "Tone read was short.");
            // Allow even the lowest-frequency filter to settle before measuring RMS.
            if (i < 50) continue;
            for (int s = 0; s < block.Length; s += 2)
            {
                Require(float.IsFinite(block[s]) && block[s + 1] == 0, "Stereo isolation or finite output failed.");
                sum += (double)block[s] * block[s];
                count++;
            }
        }
        return Math.Sqrt(sum / count);
    }

    private static void CheckRampAndReset()
    {
        var source = new ConstantSource();
        var eq = new MasterEqualizerSource(source);
        var boosted = EqualizerSettings.Flat.WithEnabled(true).WithOutputGain(6);
        eq.Configure(boosted);
        float gain = (float)Math.Pow(10, .3);
        var buffer = new float[2 * RampFrames];
        int frame = 0;
        foreach (int count in new[] { 127, 352, 1 })
        {
            Require(eq.Read(buffer.AsSpan(0, count * 2)) == count, "Split ramp read failed.");
            for (int i = 0; i < count; i++, frame++)
            {
                float expected = Level * (1 + (gain - 1) * (frame + 1) / RampFrames);
                Require(Math.Abs(buffer[i * 2] - expected) < 1e-6f &&
                    Math.Abs(buffer[i * 2 + 1] + expected) < 1e-6f, "Ramp changed with the read block size.");
            }
            // The currently crossing filter banks must finish before the next change begins.
            if (frame == 127) eq.Configure(EqualizerSettings.Flat);
        }
        Require(eq.Read(buffer) == RampFrames, "Return-to-bypass ramp failed.");
        for (int i = 0; i < RampFrames; i++)
        {
            float expected = Level * (gain + (1 - gain) * (i + 1) / RampFrames);
            Require(Math.Abs(buffer[i * 2] - expected) < 1e-6f, "Queued profile change broke the gain ramp.");
        }
        Require(eq.Read(buffer) == RampFrames && buffer[0] == Level && buffer[1] == -Level,
            "Completed disable ramp was not a transparent bypass.");

        // Reset must clear both banks' history and immediately adopt the latest configuration.
        var tone = new ToneSource(60, Rate);
        var filter = new MasterEqualizerSource(tone);
        filter.Configure(EqualizerSettings.Flat.WithEnabled(true).WithGain(0, 12));
        filter.Reset();
        Require(filter.Read(buffer) == RampFrames, "Initial filtered read failed.");
        var first = (float[])buffer.Clone();
        for (int i = 0; i < 8; i++) filter.Read(buffer);
        tone.Position = 0;
        filter.Reset();
        Require(filter.Read(buffer) == RampFrames && buffer.AsSpan().SequenceEqual(first),
            "Reset left stale filter state.");
        eq.Configure(boosted);
        eq.Reset();
        Require(eq.Read(buffer) == RampFrames && Math.Abs(buffer[0] - Level * gain) < 1e-6f,
            "Reset did not adopt the latest settings without a ramp.");
    }

    private static void CheckFrameBounds()
    {
        try { _ = new MasterEqualizerSource(null!); throw new InvalidOperationException("Null source accepted."); }
        catch (ArgumentNullException) { }
        try { _ = new MasterEqualizerSource(new ConstantSource(0)); throw new InvalidOperationException("Invalid sample rate accepted."); }
        catch (ArgumentOutOfRangeException) { }

        var source = new ConstantSource { Limit = 2 };
        var eq = new MasterEqualizerSource(source);
        eq.Configure(EqualizerSettings.Flat.WithEnabled(true).WithOutputGain(6));
        eq.Reset();
        var block = new float[9];
        Array.Fill(block, -99f);
        Require(eq.Read(block) == 2 && block.AsSpan(4).ToArray().All(v => v == -99f),
            "An active EQ wrote past a partial read.");
        source.Limit = 0;
        Array.Fill(block, -99f);
        Require(eq.Read(block) == 0 && block.All(v => v == -99f), "Empty read modified the destination.");
        foreach (int result in new[] { -1, 5 })
        {
            var invalid = new MasterEqualizerSource(new InvalidSource(result));
            try { invalid.Read(block); throw new InvalidOperationException("Invalid frame count accepted."); }
            catch (InvalidDataException) { }
        }
    }

    private static void CheckRenderAllocation()
    {
        var eq = new MasterEqualizerSource(new ConstantSource());
        var profile = EqualizerSettings.Flat.WithEnabled(true);
        for (int band = 0; band < EqualizerSettings.Frequencies.Count; band++) profile = profile.WithGain(band, 3);
        var block = new float[1024 * 2];
        eq.Configure(profile);
        eq.Reset();
        for (int i = 0; i < 64; i++) eq.Read(block);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 128; i++) eq.Read(block);
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Steady-state equalizer Read allocated memory.");
        eq.Configure(EqualizerSettings.Flat);
        before = GC.GetAllocatedBytesForCurrentThread();
        eq.Read(block);
        eq.Read(block);
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Equalizer transition or bypass allocated memory.");
    }

    private sealed class ToneSource(int frequency, int rate) : IPcmSource
    {
        public int SampleRate => rate;
        public long Position { get; set; }
        public int Read(Span<float> output)
        {
            int count = output.Length / 2;
            for (int i = 0; i < count; i++, Position++)
            {
                output[2 * i] = Level * (float)Math.Sin(2 * Math.PI * frequency * Position / rate);
                output[2 * i + 1] = 0;
            }
            return count;
        }
    }

    private sealed class ConstantSource(int rate = Rate) : IPcmSource
    {
        public int SampleRate => rate;
        public int Limit { get; set; } = int.MaxValue;
        public int Read(Span<float> output)
        {
            int count = Math.Min(Limit, output.Length / 2);
            for (int i = 0; i < count; i++)
            { output[i * 2] = Level; output[i * 2 + 1] = -Level; }
            return count;
        }
    }

    private sealed class InvalidSource(int result) : IPcmSource
    {
        public int SampleRate => Rate;
        public int Read(Span<float> output) => result;
    }

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}
