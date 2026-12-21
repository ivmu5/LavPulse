using Laveyana.Audio;
using Laveyana.Audio.Processing.Transitions;

internal static class TransitionChecks
{
    private const float Level = .25f;

    public static void Run()
    {
        CheckCurve();
        CheckMix();
        CheckTransport();
        CheckPartialTail();
        CheckInvalidInputs();
        CheckAllocations();
        Console.WriteLine("OK: standalone equal-power curve, scalar/SIMD parity, transport envelope, short-tail termination, bounds and zero managed render allocations.");
    }

    private static void CheckCurve()
    {
        Require(HyperbolicFade.Gains(0) == (0f, 1f) &&
            HyperbolicFade.Gains(1) == (1f, 0f), "Crossfade endpoints changed.");
        float last = 0;
        for (int i = 0; i <= 1024; i++)
        {
            float p = i / 1024f;
            var (enter, leave) = HyperbolicFade.Gains(p);
            var (mirrorEnter, mirrorLeave) = HyperbolicFade.Gains(1 - p);
            Require(enter >= last && Math.Abs(enter * enter + leave * leave - 1) < 2e-6f &&
                enter == mirrorLeave && leave == mirrorEnter, "Crossfade lost monotonicity, constant power or symmetry.");
            last = enter;
        }
    }

    private static void CheckMix()
    {
        var random = new Random(933);
        // Include indices beyond float32's exact integer range: the module must fall back
        // to scalar indices there instead of accumulating lanes from a rounded base.
        foreach (int length in new[] { 2, 7, 509, 1027, 576000, 16777219, int.MaxValue })
        {
            int count = Math.Min(1023, length);
            foreach (int start in new[] { 0, (length - count) / 2, length - count })
            {
                var outgoing = Enumerable.Range(0, 2 * count).Select(_ => 2 * random.NextSingle() - 1).ToArray();
                var input = Enumerable.Range(0, outgoing.Length).Select(_ => 2 * random.NextSingle() - 1).ToArray();
                var expected = (float[])outgoing.Clone();
                var split = (float[])outgoing.Clone();
                for (int frame = 0; frame < count; frame++)
                {
                    float progress = (start + frame) / (float)(length - 1);
                    float a = progress / (2.5f - 1.5f * progress);
                    float r = 1 - progress;
                    float b = r / (2.5f - 1.5f * r);
                    float scale = 1 / MathF.Sqrt(a * a + b * b);
                    expected[2 * frame] = expected[2 * frame] * (b * scale) + input[2 * frame] * (a * scale);
                    expected[2 * frame + 1] = expected[2 * frame + 1] * (b * scale) + input[2 * frame + 1] * (a * scale);
                }
                HyperbolicFade.Mix(outgoing, input, start, length);
                for (int offset = 0; offset < count;)
                {
                    int frames = Math.Min(count - offset, 13);
                    HyperbolicFade.Mix(split.AsSpan(offset * 2, frames * 2), input.AsSpan(offset * 2, frames * 2),
                        start + offset, length);
                    offset += frames;
                }
                for (int sample = 0; sample < outgoing.Length; sample++)
                    Require(Bits(outgoing[sample]) == Bits(expected[sample]) && Bits(split[sample]) == Bits(expected[sample]),
                        "Crossfade changed with vector lanes or block partition.");
            }
        }
        HyperbolicFade.Mix([], [], 2, 2);
    }

    private static void CheckTransport()
    {
        // At 44.1 kHz 2 ms covers 88 frames, rather than the old hard-coded 96.
        var source = new ConstantSource(44100);
        var fade = new TransportFadeSource(source, 2);
        var block = new float[2 * 100 + 1];
        int position = 0;
        foreach (int requested in new[] { 7, 31, 62 })
        {
            Array.Fill(block, -99);
            Require(fade.Read(block.AsSpan(0, requested * 2 + 1)) == requested &&
                fade.LastReadFrames == requested && block[requested * 2] == -99,
                "Startup changed a partial/odd buffer boundary.");
            for (int i = 0; i < requested; i++, position++)
            {
                float gain = HyperbolicFade.Gains(Math.Min(1, position / 87f)).Incoming;
                Require(Math.Abs(block[i * 2] - Level * gain) < 1e-6f &&
                    Math.Abs(block[i * 2 + 1] + Level * gain) < 1e-6f,
                    "Startup did not use the fixed source sample rate and stereo clock.");
            }
        }
        Require(source.Consumed == 100 && fade.RequestPause(1) && !fade.RequestPause(2), "Pause publication changed.");
        CheckPause(fade, source, 44, 1, block);

        var interruptedSource = new ConstantSource(44100);
        var interrupted = new TransportFadeSource(interruptedSource, 2);
        Require(interrupted.Read(block.AsSpan(0, 38)) == 19, "Short startup failed.");
        float last = HyperbolicFade.Gains(18 / 87f).Incoming;
        Require(interrupted.RequestPause(1), "Pause during startup was not accepted.");
        CheckPause(interrupted, interruptedSource, 44, last, block);

        var immediateSource = new ConstantSource(48000);
        var immediate = new TransportFadeSource(immediateSource, 0);
        Require(immediate.RequestPause(0) && immediate.Read(block) == 0 && immediateSource.Calls == 0,
            "Immediate pause consumed audio.");
        var unstarted = new TransportFadeSource(immediateSource, 100);
        Require(unstarted.RequestPause(100) && unstarted.Read(block) == 0 && immediateSource.Calls == 0,
            "Pause before audible startup consumed audio.");
        var oneFrame = new TransportFadeSource(new ConstantSource(1000), 1);
        Require(oneFrame.Read(block.AsSpan(0, 2)) == 1 && block[0] == Level &&
            oneFrame.RequestPause(1) && oneFrame.Read(block) == 1 && block[0] == 0 && oneFrame.Read(block) == 0,
            "One-frame transport envelope missed its endpoint.");
    }

    private static void CheckPause(TransportFadeSource fade, ConstantSource source, int length, float initial, float[] block)
    {
        int begin = source.Consumed;
        int position = 0;
        while (position < length)
        {
            Array.Fill(block, -99);
            int requested = position == 0 ? 17 : 100;
            int expected = Math.Min(requested, length - position);
            Require(fade.Read(block.AsSpan(0, 2 * requested + 1)) == expected &&
                fade.LastReadFrames == expected && block[2 * expected] == -99, "Pause read beyond envelope or buffer.");
            for (int frame = 0; frame < expected; frame++, position++)
            {
                float value = Level * initial * HyperbolicFade.Gains(position / (float)(length - 1)).Outgoing;
                Require(Math.Abs(block[2 * frame] - value) < 1e-6f &&
                    Math.Abs(block[2 * frame + 1] + value) < 1e-6f, "Pause envelope jumped or changed length.");
            }
        }
        Require(source.Consumed == begin + length && fade.Read(block) == 0 && fade.LastReadFrames == 0 &&
            source.Consumed == begin + length, "Completed pause consumed more frames.");
    }

    private static void CheckPartialTail()
    {
        var source = new ConstantSource(48000) { Limit = 0 };
        var fade = new TransportFadeSource(source, 0);
        var output = new float[20];
        Require(fade.RequestPause(100) && fade.Read(output) == 0, "Empty pause read was not retryable.");
        source.Limit = 4;
        Array.Fill(output, -99);
        Require(fade.Read(output) == 4 && output[0] == Level && output[6] == 0 && output[8] == -99,
            "Short tail did not taper only available frames to silence.");
        int calls = source.Calls;
        source.Limit = int.MaxValue;
        Require(fade.Read(output) == 0 && fade.LastReadFrames == 0 && source.Calls == calls,
            "A later read resurrected a completed short fade.");
    }

    private static void CheckInvalidInputs()
    {
        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, -.1f, 1.1f })
            Reject<ArgumentOutOfRangeException>(() => HyperbolicFade.Gains(bad));
        float[] a = [1,2,3,4], b = [4,3,2,1];
        Reject<ArgumentException>(() => HyperbolicFade.Mix(a, b.AsSpan(0, 2), 0, 2));
        Reject<ArgumentException>(() => HyperbolicFade.Mix(a.AsSpan(0, 3), b.AsSpan(0, 3), 0, 2));
        Reject<ArgumentException>(() => HyperbolicFade.Mix(a, a, 0, 2));
        Reject<ArgumentOutOfRangeException>(() => HyperbolicFade.Mix(a, b, 0, 1));
        Reject<ArgumentOutOfRangeException>(() => HyperbolicFade.Mix(a, b, -1, 2));
        Reject<ArgumentOutOfRangeException>(() => HyperbolicFade.Mix(a, b, 1, 2));
        Require(a.SequenceEqual([1f,2f,3f,4f]), "Invalid mix changed the output before rejecting input.");
        Reject<ArgumentNullException>(() => _ = new TransportFadeSource(null!, 0));
        Reject<ArgumentOutOfRangeException>(() => _ = new TransportFadeSource(new ConstantSource(0), 0));
        Reject<ArgumentOutOfRangeException>(() => _ = new TransportFadeSource(new ConstantSource(48000), 3001));
        Reject<ArgumentOutOfRangeException>(() => _ = new TransportFadeSource(new ConstantSource(int.MaxValue), 3000));
        var transport = new TransportFadeSource(new ConstantSource(48000), 0);
        Reject<ArgumentOutOfRangeException>(() => transport.RequestPause(-1));
        foreach (int invalid in new[] { -1, 3 })
        {
            var broken = new TransportFadeSource(new InvalidSource(invalid), 0);
            Reject<InvalidDataException>(() => broken.Read(a));
        }
    }

    private static void CheckAllocations()
    {
        var output = new float[2048];
        var input = new float[2048];
        Array.Fill(input, .125f);
        var fade = new TransportFadeSource(new ConstantSource(48000), 3000);
        for (int i = 0; i < 32; i++) { HyperbolicFade.Mix(output, input, 1000, 576000); fade.Read(output); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++) { HyperbolicFade.Mix(output, input, 1000, 576000); fade.Read(output); }
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Crossfade/startup rendering allocated memory.");
        fade.RequestPause(3000);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++) fade.Read(output);
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Transport pause rendering allocated memory.");
    }

    private sealed class ConstantSource(int rate) : IPcmSource
    {
        public int SampleRate => rate;
        public int Limit { get; set; } = int.MaxValue;
        public int Consumed { get; private set; }
        public int Calls { get; private set; }

        public int Read(Span<float> output)
        {
            Calls++;
            int count = Math.Min(Limit, output.Length / 2);
            for (int i = 0; i < count; i++) { output[i * 2] = Level; output[i * 2 + 1] = -Level; }
            Consumed += count;
            return count;
        }
    }

    private sealed class InvalidSource(int frames) : IPcmSource
    {
        public int SampleRate => 48000;
        public int Read(Span<float> output) => frames;
    }

    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Invalid input was accepted: " + typeof(T).Name);
    }
    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}
