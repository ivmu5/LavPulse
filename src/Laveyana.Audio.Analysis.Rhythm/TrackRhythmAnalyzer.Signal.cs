using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Rhythm;

public static partial class RhythmAnalyzer
{
    private static double LocalPhaseCorrection(IReadOnlyList<Onset> onsets, double position,
        double spacing, double hopsPerSecond, bool useStrong, int missed, double start, double end)
    {
        double radius = 2.1 * hopsPerSecond;
        double first = Math.Max(start, position - radius), last = Math.Min(end, position + radius);
        double real = 0, imaginary = 0, total = 0, squares = 0;
        for (int i = LowerBound(onsets, first); i < onsets.Count && onsets[i].Index <= last; i++)
        {
            var onset = onsets[i];
            double weight = useStrong ? Math.Max(BeatWeight(onset) * 2, onset.Strength * .20) : onset.Strength;
            double distance = Math.Abs(onset.Index - position) / radius;
            weight *= 1 - .6 * Math.Min(1, distance);
            (double sine, double cosine) = Math.SinCos((onset.Index - position) * Math.Tau / spacing);
            real += weight * cosine;
            imaginary += weight * sine;
            total += weight;
            squares += weight * weight;
        }
        if (squares <= 0 || total * total / squares < 4) return 0;
        double coherence = Math.Sqrt(real * real + imaginary * imaginary) / total;
        if (coherence < (useStrong ? .38 : .30)) return 0;
        double delta = Math.Atan2(imaginary, real) * spacing / Math.Tau;
        return Math.Clamp(delta * (missed >= 3 ? .85 : .45), -spacing * .20, spacing * .20);
    }

    private static int LowerBound(IReadOnlyList<Onset> onsets, double index)
    {
        int low = 0, high = onsets.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (onsets[mid].Index < index) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    private static double TempoAt(double hop, double[] tempi, int stride, int firstWindow, int endWindow)
    {
        double index = Math.Clamp(hop / stride, firstWindow, endWindow - 1);
        int first = (int)index;
        int second = Math.Min(first + 1, endWindow - 1);
        return tempi[first] + (tempi[second] - tempi[first]) * Math.Clamp(index - first, 0, 1);
    }

    // Integrate the linear tempo trajectory until one whole beat has elapsed.
    // Using only the BPM at the current position (Euler stepping) creates a
    // systematic phase bias during accelerando and ritardando.
    internal static double NextBeatSpacing(double position, double[] tempi, int stride,
        int firstWindow, int endWindow, double hopsPerSecond)
    {
        double remaining = 60 * hopsPerSecond;
        double start = position;
        double first = (double)firstWindow * stride;
        double last = (double)(endWindow - 1) * stride;
        while (remaining > 0)
        {
            if (position >= last || firstWindow == endWindow - 1)
                return position - start + remaining / tempi[endWindow - 1];

            double bpm, slope, boundary;
            if (position < first)
            {
                bpm = tempi[firstWindow];
                slope = 0;
                boundary = first;
            }
            else
            {
                int window = Math.Min(endWindow - 2, (int)Math.Floor(position / stride));
                double left = (double)window * stride;
                boundary = left + stride;
                slope = (tempi[window + 1] - tempi[window]) / stride;
                bpm = tempi[window] + slope * (position - left);
            }
            double distance = boundary - position;
            double endBpm = bpm + slope * distance;
            double available = (bpm + endBpm) * .5 * distance;
            if (remaining <= available)
            {
                double dt = Math.Abs(slope) < 1e-12
                    ? remaining / bpm
                    : 2 * remaining / (bpm + Math.Sqrt(Math.Max(0, bpm * bpm + 2 * slope * remaining)));
                return position - start + Math.Min(distance, dt);
            }
            remaining -= available;
            position = boundary;
        }
        return position - start;
    }

    private static List<Onset> DetectOnsets(IReadOnlyList<RhythmEnergy> energy, double hopsPerSecond,
        CancellationToken token)
    {
        int count = energy.Count;
        var novelty = new float[count];
        var prefix = new double[count + 1];
        ValidateEnergy(energy[0]);
        for (int i = 1; i < count; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            RhythmEnergy now = energy[i], before = energy[i - 1];
            ValidateEnergy(now);
            float bassChange = Math.Max(0, now.Low - before.Low);
            float midChange = Math.Max(0, now.Mid - before.Mid);
            // High-only clicks, hats and harmonics are weak beat evidence.
            novelty[i] = bassChange * 1.9f + midChange * .85f +
                Math.Max(0, now.High - before.High) * .25f;
            if (!float.IsFinite(novelty[i])) throw new InvalidDataException("Rhythm energy overflow.");
            prefix[i + 1] = prefix[i] + novelty[i];
        }

        int radius = Math.Max(2, (int)Math.Round(hopsPerSecond));
        int minDistance = Math.Max(2, (int)Math.Round(hopsPerSecond * .08));
        var result = new List<Onset>();
        for (int i = 1; i < count - 1; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            int first = Math.Max(0, i - radius), last = Math.Min(count, i + radius + 1);
            float average = (float)((prefix[last] - prefix[first]) / (last - first));
            float rise = novelty[i];
            // Relative thresholds keep quietly mastered tracks measurable. Compare each
            // candidate against both nearby attacks and its local band energy.
            float energyAtPeak = energy[i].Low * 1.9f + energy[i].Mid * .85f + energy[i].High * .25f;
            if (rise < Math.Max(.000001f, average * 1.8f) ||
                rise < energyAtPeak * .04f ||
                rise <= novelty[i - 1] || rise < novelty[i + 1]) continue;

            var current = energy[i];
            var prior = energy[i-1];
            float bassShare = Math.Clamp(Math.Max(0, current.Low-prior.Low) * 1.9f / rise, 0, 1);
            float midShare = Math.Clamp(Math.Max(0, current.Mid-prior.Mid) * .85f / rise, 0, 1);
            float prominence = rise / (rise + Math.Max(.000001f, average * 2));
            float strength = prominence * (.16f + 1.7f * bassShare + .75f * midShare);
            float accent = prominence * (1.3f * bassShare + .9f * midShare);
            if (result.Count > 0 && i - result[^1].Index < minDistance)
            {
                if (strength > result[^1].Strength)
                    result[^1] = new Onset(i, strength, accent);
            }
            else result.Add(new Onset(i, strength, accent));
        }
        return result;
    }

    private static void ValidateEnergy(RhythmEnergy value)
    {
        if (!float.IsFinite(value.Low) || !float.IsFinite(value.Mid) || !float.IsFinite(value.High) ||
            value.Low < 0 || value.Mid < 0 || value.High < 0)
            throw new InvalidDataException("Invalid rhythm energy.");
    }

    /// <summary>Store only prominent low/mid attacks for the small visual markers.</summary>
    private static long[] StoreTransients(List<Onset> onsets, int hopFrames, long totalFrames, float minimumAccent)
    {
        int minimumDistance = Math.Max(2, (int)Math.Round(.16 * PlaybackFormat.SampleRate / hopFrames));
        var accents = new List<Onset>();
        foreach (Onset onset in onsets)
        {
            if (onset.Accent < minimumAccent) continue;
            if (accents.Count > 0 && onset.Index - accents[^1].Index < minimumDistance)
            {
                if (onset.Accent > accents[^1].Accent) accents[^1] = onset;
            }
            else accents.Add(onset);
        }
        int stride = Math.Max(1, (int)Math.Ceiling(accents.Count / (double)MaximumStoredTransients));
        if (accents.Count == 0) return [];
        var result = new long[(accents.Count - 1) / stride + 1];
        for (int i = 0; i < result.Length; i++)
            result[i] = Math.Min(totalFrames - 1, (long)accents[i * stride].Index * hopFrames);
        return result;
    }

    private static TrackOnsetDiagnostic[] SampleCandidates(IReadOnlyList<Onset> onsets,
        int framesPerHop, long totalFrames)
    {
        int step = Math.Max(1, (int)Math.Ceiling(onsets.Count / (double)MaximumStoredTransients));
        int count = onsets.Count == 0 ? 0 : (onsets.Count - 1) / step + 1;
        if (count == 0) return [];
        var result = new TrackOnsetDiagnostic[count];
        for (int i = 0; i < count; i++)
        {
            var hit = onsets[i * step];
            result[i] = new(Math.Min(totalFrames - 1, (long)hit.Index * framesPerHop),
                hit.Strength, hit.Accent);
        }
        return result;
    }

    private static TrackBeatGrid Empty(long[]? transients = null) => new(0, 0, 0, transients ?? []);
}
