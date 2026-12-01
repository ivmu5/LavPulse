using Laveyana.Audio.Playback;

/// <summary>Cycle-preserving phase experiment for offline report replay.</summary>
internal static class RhythmPhaseRefinement
{
    internal const int Radius = 8;
    internal const int Hop = RhythmAuditFlux.HopFrames;
    internal const int StateCount = 2 * Radius + 1;
    internal const double StepPenalty = .025;
    internal const double AnchorPenalty = .10;
    private const int MeanRadius = 100;
    private const int GaussianRadius = 5;
    private static readonly double[] Gaussian = BuildGaussian();

    internal static float[] BuildBroadbandSignal(IReadOnlyList<RhythmSpectrumFrame> raw)
    {
        int count = raw.Count;
        if (count == 0) return [];
        var broadband = new float[count];
        for (int band = 0; band < 5; band++)
        {
            double sum = MeanRadius * (double)raw[0].Band(band);
            for (int i = 0; i <= MeanRadius; i++)
                sum += raw[Math.Min(i, count - 1)].Band(band);
            for (int i = 0; i < count; i++)
            {
                double value = raw[i].Band(band);
                broadband[i] += (float)(value / (value + Math.Max(0, sum / (2 * MeanRadius + 1)) + 1e-6));
                sum += (double)raw[Math.Min(count - 1, i + MeanRadius + 1)].Band(band) -
                    raw[Math.Max(0, i - MeanRadius)].Band(band);
            }
        }

        for (int i = 0; i < count; i++) broadband[i] /= 5;
        var smoothed = new float[count];
        for (int i = 0; i < count; i++)
        {
            double sum = 0;
            for (int offset = -GaussianRadius; offset <= GaussianRadius; offset++)
                sum += Gaussian[offset + GaussianRadius] * broadband[Math.Clamp(i + offset, 0, count - 1)];
            smoothed[i] = (float)sum;
        }

        return smoothed;
    }

    private static double[] BuildGaussian()
    {
        const double sigma = 1.2;
        double[] weights = new double[2 * GaussianRadius + 1];
        for (int i = -GaussianRadius; i <= GaussianRadius; i++)
            weights[i + GaussianRadius] = Math.Exp(-.5 * i * i / (sigma * sigma));
        double sum = weights.Sum();
        for (int i = 0; i < weights.Length; i++) weights[i] /= sum;
        return weights;
    }

    internal static long[] Refine(ReadOnlySpan<long> grid, ReadOnlySpan<float> signal, long totalFrames)
    {
        if (grid.Length <= 2 || signal.IsEmpty) return grid.ToArray();
        var history = new byte[checked(grid.Length * StateCount)];
        Span<double> previous = stackalloc double[StateCount];
        Span<double> current = stackalloc double[StateCount];
        int lastState = Radius;
        for (int beat = 0; beat < grid.Length; beat++)
        {
            long frame = grid[beat];
            long before = beat > 0 ? frame - grid[beat - 1] : long.MaxValue;
            long after = beat + 1 < grid.Length ? grid[beat + 1] - frame : long.MaxValue;
            long limit = Math.Min(before, after) / 3;
            if (frame < 0 || frame >= totalFrames || before <= 0 || after <= 0)
                throw new ArgumentException("Beat frames must increase inside the track.", nameof(grid));

            Span<byte> sources = history.AsSpan(beat * StateCount, StateCount);
            if (beat == 0) current.Clear();
            else MaxTransitions(previous, current, sources);
            double best = double.NegativeInfinity;
            for (int state = 0; state < StateCount; state++)
            {
                int shift = (state - Radius) * Hop;
                if (Math.Abs(shift) > limit || shift < -frame || shift >= totalFrames - frame)
                {
                    current[state] = double.NegativeInfinity;
                    continue;
                }
                current[state] += Emission(frame + shift, state, signal);
                if (current[state] > best)
                {
                    best = current[state];
                    lastState = state;
                }
            }
            if (beat > 0)
                for (int state = 0; state < StateCount; state++) current[state] -= best;
            Span<double> scratch = previous;
            previous = current;
            current = scratch;
        }

        var result = new long[grid.Length];
        for (int beat = result.Length - 1; beat >= 0; beat--)
        {
            result[beat] = grid[beat] + (lastState - Radius) * Hop;
            lastState = history[beat * StateCount + lastState];
        }
        return result;
    }

    internal static double Emission(long time, int state, ReadOnlySpan<float> signal)
    {
        long tick = time / Hop;
        int left = (int)Math.Min(tick, signal.Length - 1);
        int right = Math.Min(left + 1, signal.Length - 1);
        double fraction = (time % Hop) / (double)Hop;
        double value = signal[left] + ((double)signal[right] - signal[left]) * fraction;
        double relativeShift = (state - Radius) / (double)Radius;
        return value - AnchorPenalty * (relativeShift * relativeShift);
    }

    // For sources left of the destination, maximize previous[source]+penalty*source.
    // The right half has the opposite sign. The two scans carry the maximizing state.
    internal static void MaxTransitions(ReadOnlySpan<double> previous, Span<double> current, Span<byte> sources)
    {
        int best = 0;
        for (int i = 0; i < StateCount; i++)
        {
            if (previous[i] > previous[best] - StepPenalty * (i - best)) best = i;
            current[i] = previous[best] - StepPenalty * (i - best);
            sources[i] = (byte)best;
        }
        best = StateCount - 1;
        for (int i = StateCount - 1; i >= 0; i--)
        {
            if (previous[i] >= previous[best] - StepPenalty * (best - i)) best = i;
            double score = previous[best] - StepPenalty * (best - i);
            if (score > current[i] || score == current[i] && best < sources[i])
            {
                sources[i] = (byte)best;
                current[i] = score;
            }
        }
    }
}
