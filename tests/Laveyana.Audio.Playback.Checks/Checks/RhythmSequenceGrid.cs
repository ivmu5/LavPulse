using System.Buffers;

/// <summary>Experimental beat generator on a supplied guide and the 100 Hz observation clock.</summary>
internal static class RhythmSequenceGrid
{
    private const int Hop = 480;
    private const int MaxObservationFrames = 1_000_000;

    internal static long[] Decode(ReadOnlySpan<float> signal, ReadOnlySpan<long> guide, long total,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (total <= 0 || signal.Length != (total - 1) / Hop + 1 || signal.Length > MaxObservationFrames ||
            guide.Length > MaxObservationFrames)
            throw new InvalidDataException("Invalid beat observation clock.");
        long previous = -1;
        foreach (long frame in guide)
        {
            if (frame <= previous || frame >= total) throw new InvalidDataException("Invalid guide timestamps.");
            previous = frame;
        }
        float min = 1, max = 0;
        foreach (float value in signal)
        {
            if (!float.IsFinite(value) || value is < 0 or > 1) throw new InvalidDataException("Invalid beat support.");
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
        if (signal.Length < 30 || max - min <= 1e-6f) return [];
        if (guide.Length < 5) return guide.ToArray();

        var midpoints = new double[guide.Length - 1];
        var periods = new double[midpoints.Length];
        var ordered = new double[periods.Length];
        for (int i = 0; i < periods.Length; i++)
            ordered[i] = guide[i + 1] / (double)Hop - guide[i] / (double)Hop;
        Array.Sort(ordered);
        double median = (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) * .5;
        int kept = 0;
        for (int i = 0; i < periods.Length; i++)
        {
            double left = guide[i] / (double)Hop, right = guide[i + 1] / (double)Hop;
            double gap = right - left;
            if (gap < Math.Max(20, .53 * median) || gap > Math.Min(200, 1.65 * median)) continue;
            midpoints[kept] = (left + right) * .5;
            periods[kept++] = gap;
        }
        if (kept == 0) return guide.ToArray();
        Span<double> window = stackalloc double[7];
        for (int i = 0; i < kept; i++)
        {
            for (int k = 0; k < window.Length; k++) window[k] = periods[Math.Clamp(i + k - 3, 0, kept - 1)];
            window.Sort();
            ordered[i] = window[3];
        }
        var buffer = ArrayPool<double>.Shared.Rent(signal.Length);
        double[]? scores = null;
        int[]? parents = null;
        try
        {
            Span<double> drive = buffer.AsSpan(0, signal.Length);
            scores = ArrayPool<double>.Shared.Rent(signal.Length);
            parents = ArrayPool<int>.Shared.Rent(signal.Length);
            double cycle = 0;
            int upper = 0;
            for (int i = 0; i < drive.Length; i++)
            {
                while (upper < kept && midpoints[upper] < i) upper++;
                double period = upper == 0 ? ordered[0] : upper == kept ? ordered[kept - 1] :
                    Linear(ordered[upper - 1], ordered[upper], i - midpoints[upper - 1], midpoints[upper] - midpoints[upper - 1]);
                drive[i] = cycle += 1 / period;
            }
            long[] path = Generate(signal, drive, scores, parents, total, token);
            return path.Length < 4 ? path : Regularize(path, signal, drive, token);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(buffer);
            if (scores is not null) ArrayPool<double>.Shared.Return(scores);
            if (parents is not null) ArrayPool<int>.Shared.Return(parents);
        }
    }

    private static long[] Generate(ReadOnlySpan<float> signal, ReadOnlySpan<double> drive,
        Span<double> score, Span<int> parent, long total, CancellationToken token)
    {
        int first = 0, stop = 0;
        const int half = 50;
        double mean = half * (double)signal[0];
        for (int j = 0; j <= half; j++) mean += signal[Math.Min(j, signal.Length - 1)];
        for (int t = 0; t < signal.Length; t++)
        {
            if ((t & 2047) == 0) token.ThrowIfCancellationRequested();
            while (first < t && drive[t] - drive[first] > 1.4) first++;
            stop = Math.Max(first, stop);
            while (stop < t && drive[t] - drive[stop] >= .6) stop++;
            double highest = drive[t] - drive[0] <= 1.2 ? 0 : double.NegativeInfinity;
            int best = -1;
            for (int u = first; u < stop; u++)
            {
                double drift = drive[t] - drive[u] - 1;
                double possible = score[u] - 5 * drift * drift;
                if (possible <= highest) continue;
                highest = possible;
                best = u;
            }
            score[t] = highest + (signal[t] - (float)(mean / (2 * half + 1)));
            parent[t] = best;
            mean += (double)signal[Math.Min(t + half + 1, signal.Length - 1)] - signal[Math.Max(0, t - half)];
        }
        double bestScore = double.NegativeInfinity;
        int selected = -1;
        for (int t = signal.Length - 1; t >= 0 && drive[^1] - drive[t] <= 1.2; t--)
        {
            if (score[t] <= bestScore) continue;
            bestScore = score[t];
            selected = t;
        }
        var path = new List<long>();
        for (int t = selected; t >= 0; t = parent[t])
        {
            float shift = 0;
            if (t > 0 && t + 1 < signal.Length && signal[t] > signal[t - 1] && signal[t] > signal[t + 1])
                shift = .5f * (signal[t - 1] - signal[t + 1]) / (signal[t - 1] - 2 * signal[t] + signal[t + 1]);
            long frame = (long)Math.Round(Hop * (t + (double)shift));
            if (frame >= 0 && frame < total) path.Add(frame);
        }
        path.Reverse();
        return path.ToArray();
    }

    private static long[] Regularize(long[] original, ReadOnlySpan<float> signal, ReadOnlySpan<double> drive,
        CancellationToken token)
    {
        var diagonal = new double[original.Length];
        var fit = new double[original.Length];
        var coupling = new double[original.Length - 1];
        double last = 0;
        for (int i = 0; i < original.Length; i++)
        {
            double time = Math.Min(original[i] / (double)Hop, signal.Length - 1);
            int left = (int)time, right = Math.Min(left + 1, signal.Length - 1);
            double pos = time - left;
            double residual = Linear(drive[left], drive[right], pos, 1) - i;
            double onset = Linear(signal[left], signal[right], pos, 1);
            diagonal[i] = .30 + 3 * onset * onset;
            fit[i] = diagonal[i] * residual;
            if (i > 0 && Math.Abs(residual - last) <= .22) coupling[i - 1] = 4;
            last = residual;
        }
        for (int i = 0; i < coupling.Length; i++)
        {
            diagonal[i] += coupling[i];
            diagonal[i + 1] += coupling[i];
        }
        for (int i = 1; i < fit.Length; i++)
        {
            double factor = coupling[i - 1] / diagonal[i - 1];
            diagonal[i] -= factor * coupling[i - 1];
            fit[i] += factor * fit[i - 1];
        }
        fit[^1] /= diagonal[^1];
        for (int i = fit.Length - 2; i >= 0; i--)
            fit[i] = (fit[i] + coupling[i] * fit[i + 1]) / diagonal[i];
        var corrected = new long[original.Length];
        int upper = 0;
        for (int i = 0; i < corrected.Length; i++)
        {
            if ((i & 511) == 0) token.ThrowIfCancellationRequested();
            double cycle = fit[i] + i;
            if (i > 0 && cycle <= fit[i - 1] + i - 1) return original;
            while (upper < drive.Length && drive[upper] < cycle) upper++;
            double time = upper == 0 ? 0 : upper == drive.Length ? drive.Length - 1 :
                Linear(upper - 1, upper, cycle - drive[upper - 1], drive[upper] - drive[upper - 1]);
            corrected[i] = (long)Math.Round(time * Hop);
            if (i > 0 && corrected[i] <= corrected[i - 1]) return original;
        }
        return corrected;
    }

    private static double Linear(double left, double right, double offset, double width) =>
        left + (right - left) / width * offset;
}
