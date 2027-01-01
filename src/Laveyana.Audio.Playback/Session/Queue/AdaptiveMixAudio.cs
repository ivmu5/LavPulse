using System.Runtime.InteropServices;

namespace Laveyana.Audio.Playback;

/// <summary>Bounded, prepared WSOLA intro. Render owners only copy samples
/// and publish the nominal source clock; the final grain ends on a native
/// PCM boundary so the original reader can resume without changing pitch.</summary>
internal sealed class AdaptiveMixAudio
{
    private const int Rate = PlaybackFormat.SampleRate;
    private const int Channels = PlaybackFormat.Channels;
    private const int Hop = Rate / 50; // 20 ms overlap; 40 ms grains.
    private const int Grain = 2 * Hop;
    private const int Search = Rate * 75 / 10_000; // +/- 7.5 ms.
    internal const int MaximumReleaseFrames = 4 * Rate;
    private readonly int _releaseFrames;
    internal long StartSourceFrame { get; }
    private readonly double _rate;

    private AdaptiveMixAudio(float[] samples, int fadeFrames, double rate, long entry, int releaseFrames)
    {
        Samples = samples;
        FadeFrames = fadeFrames;
        _rate = rate;
        StartSourceFrame = entry;
        _releaseFrames = releaseFrames;
    }

    internal float[] Samples { get; }
    internal int FadeFrames { get; }
    internal int OutputFrames => Samples.Length / Channels;
    internal long EndSourceFrame => SourceFrameAt(OutputFrames);

    // This is a bounded nominal transport mapping, not a reconstruction of
    // individual grain positions. The local waveform alignment may differ
    // by at most Search frames during overlap-add.
    internal long SourceFrameAt(int outputFrame) =>
        StartSourceFrame + Map(Math.Clamp(outputFrame, 0, OutputFrames), FadeFrames, _rate, _releaseFrames);

    private static long Map(int frame, int fade, double rate, int releaseFrames)
    {
        if (frame <= fade) return (long)Math.Round(frame * rate);
        double t = frame - fade;
        return (long)Math.Round(fade * rate + t * rate + (1 - rate) * t * t / (2 * releaseFrames));
    }

    // A long release is preferred, but never consume the last native frame or
    // change the requested overlap to fit a short successor.
    internal static int GetReleaseFrames(long total, long entry, int fade, double rate)
    {
        double available = (total - entry - 1 - fade * rate) * 2 / (1 + rate);
        return available < Rate ? 0 : (int)Math.Min(MaximumReleaseFrames, Math.Floor(available));
    }

    /// <summary>Reads only the required head of the original PCM cache.
    /// Must run outside the audio render owner. Unsupported or unavailable
    /// preparation returns null; never modify the original cache.</summary>
    internal static AdaptiveMixAudio? TryPrepare(CachedTrack incoming, int outputFadeFrames, double incomingRate, long entry = 0, CancellationToken cancellation = default, bool retainTempo = false)
    {
        if (cancellation.IsCancellationRequested || !double.IsFinite(incomingRate) || incomingRate < .8 || incomingRate > 1.2 ||
            outputFadeFrames < Rate || outputFadeFrames > 12 * Rate || entry < 0)
            return null;

        int releaseFrames = GetReleaseFrames(incoming.Waveform.TotalFrames, entry, outputFadeFrames, incomingRate);
        if (releaseFrames == 0) return null;
        if (retainTempo) releaseFrames = 0;
        int outputFrames = outputFadeFrames + releaseFrames;
        long sourceEnd = Map(outputFrames, outputFadeFrames, incomingRate, releaseFrames);
        if (entry + sourceEnd + 1 > incoming.Waveform.TotalFrames || sourceEnd <= Grain)
            return null;
        // A bounded 16-second output plus at most 19.2 seconds of PCM16 at the entry.
        // Leave the final source frame for the native reader.
        short[] input;
        try
        {
            using var stream = new FileStream(incoming.Path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 32 * 1024, FileOptions.SequentialScan);
            if (stream.Length < (entry + sourceEnd + 1) * Channels * sizeof(short)) return null;
            input = new short[checked((int)sourceEnd * Channels)];
            stream.Position = entry * Channels * sizeof(short);
            stream.ReadExactly(MemoryMarshal.AsBytes(input.AsSpan()));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }

        if (cancellation.IsCancellationRequested) return null;
        var output = new float[outputFrames * Channels];
        if (incomingRate == 1)
        {
            Copy(input, 0, output, 0, outputFrames);
            return new(output, outputFadeFrames, incomingRate, entry, releaseFrames);
        }
        Copy(input, 0, output, 0, Grain);
        int finalStart = outputFrames - Grain;
        for (int start = Hop; start < finalStart; start += Hop)
        {
            if (cancellation.IsCancellationRequested) return null;
            int expected = (int)Map(start, outputFadeFrames, incomingRate, releaseFrames);
            int position = FindGrain(input, output, start, expected);
            Overlap(input, position, output, start);
        }
        // Force an exactly contiguous native ending, blending its head with
        // the previously synthesized overlap. The final hop is never stretched.
        Overlap(input, (int)sourceEnd - Grain, output, finalStart);
        return new(output, outputFadeFrames, incomingRate, entry, releaseFrames);
    }

    private static int FindGrain(short[] source, float[] output, int outputStart, int expected)
    {
        int maxStart = source.Length / Channels - Grain;
        int nominal = Math.Clamp(expected, 0, maxStart);
        int first = Math.Max(0, nominal - Search);
        int last = Math.Min(maxStart, nominal + Search);
        double energy = 0;
        for (int i = 0; i < Hop; i += 4)
        {
            int o = (outputStart + i) * Channels;
            double left = output[o], right = output[o + 1];
            energy += left * left + right * right;
        }
        if (energy < 1e-8) return nominal;

        int best = nominal;
        double bestScore = Score(source, output, outputStart, nominal, nominal, energy);
        // Coarse search, then sample-accurate refinement. Stereo is searched
        // together to preserve the channel relationship, including antiphase.
        for (int p = first; p <= last; p += 8)
        {
            double score = Score(source, output, outputStart, p, nominal, energy);
            if (score > bestScore) { best = p; bestScore = score; }
        }
        int refinedFirst = Math.Max(first, best - 7);
        int refinedLast = Math.Min(last, best + 7);
        for (int p = refinedFirst; p <= refinedLast; p++)
        {
            double score = Score(source, output, outputStart, p, nominal, energy);
            if (score > bestScore) { best = p; bestScore = score; }
        }
        return best;
    }

    private static double Score(short[] source, float[] output, int outputStart, int candidate,
        int nominal, double referenceEnergy)
    {
        double dot = 0, energy = 0;
        for (int i = 0; i < Hop; i += 4)
        {
            int o = (outputStart + i) * Channels;
            int s = (candidate + i) * Channels;
            double left = source[s], right = source[s + 1];
            dot += output[o] * left + output[o + 1] * right;
            energy += left * left + right * right;
        }
        if (energy < 1) return -2;
        return dot / Math.Sqrt(referenceEnergy * energy) - .025 * Math.Abs(candidate - nominal) / Search;
    }

    private static void Overlap(short[] source, int sourceStart, float[] output, int outputStart)
    {
        for (int i = 0; i < Hop; i++)
        {
            float weight = (float)i / (Hop - 1);
            int s = (sourceStart + i) * Channels, o = (outputStart + i) * Channels;
            output[o] = output[o] * (1 - weight) + source[s] * (weight / 32768f);
            output[o + 1] = output[o + 1] * (1 - weight) + source[s + 1] * (weight / 32768f);
        }
        Copy(source, sourceStart + Hop, output, outputStart + Hop, Hop);
    }

    private static void Copy(short[] source, int sourceStart, float[] output, int outputStart, int frames)
    {
        int s = sourceStart * Channels, o = outputStart * Channels;
        for (int i = 0; i < frames * Channels; i++) output[o + i] = source[s + i] / 32768f;
    }
}

