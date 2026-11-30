namespace Laveyana.Audio.Playback;

/// <summary>Continuity-constrained tempo path with a bounded linear transition.</summary>
internal static class RhythmTempoPath
{
    private const int Neighborhood = 24;

    public static int[] Select(float[,] ranking, double resolution, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int windows = ranking.GetLength(0), candidates = ranking.GetLength(1);
        if (windows == 0 || candidates == 0) return [];
        if (candidates > short.MaxValue) throw new ArgumentOutOfRangeException(nameof(ranking));
        var backtrack = new short[windows, candidates];
        var previous = new double[candidates];
        var next = new double[candidates];
        var left = new int[candidates];
        var right = new int[candidates];
        var queue = new int[candidates];
        Span<double> penalty = stackalloc double[Neighborhood + 1];
        for (int d = 0; d < penalty.Length; d++) penalty[d] = .022 * d * resolution;
        double step = .022 * resolution;
        for (int c = 0; c < candidates; c++) previous[c] = ranking[0,c];
        for (int w = 1; w < windows; w++)
        {
            token.ThrowIfCancellationRequested();
            int global = Best(previous);
            double globalValue = previous[global] - .45;
            double largest = 1;
            foreach (double value in previous) largest = Math.Max(largest, Math.Abs(value));
            // Rearranged affine keys are only used for indices. If rounding
            // can change their ordering, scan the entire layer in its original order.
            double guard = Math.ScaleB(largest + Math.Abs(step) * candidates, -48);
            bool exactOrdering = step > 0 && double.IsFinite(guard) &&
                WindowMaxima(previous, left, queue, step, guard, 1) &&
                WindowMaxima(previous, right, queue, step, guard, -1);
            if (exactOrdering)
            {
                for (int c = 0; c < candidates; c++)
                {
                    int best = global;
                    double value = globalValue;
                    int first = left[c], second = right[c];
                    double firstValue = previous[first] - penalty[c - first];
                    double secondValue = previous[second] - penalty[second - c];
                    // The left predecessor has the lower index at equality.
                    if (firstValue > value) { value = firstValue; best = first; }
                    if (secondValue > value) { value = secondValue; best = second; }
                    next[c] = value + ranking[w,c];
                    backtrack[w,c] = (short)best;
                }
            }
            else
            {
                for (int c = 0; c < candidates; c++)
                {
                    int best = global;
                    double value = globalValue;
                    int end = Math.Min(candidates - 1, c + Neighborhood);
                    for (int earlier = Math.Max(0, c - Neighborhood); earlier <= end; earlier++)
                    {
                        double score = previous[earlier] - penalty[Math.Abs(c - earlier)];
                        if (score <= value) continue;
                        best = earlier;
                        value = score;
                    }
                    next[c] = value + ranking[w,c];
                    backtrack[w,c] = (short)best;
                }
            }
            (previous, next) = (next, previous);
        }
        var path = new int[windows];
        int selected = Best(previous);
        for (int w = windows - 1; w >= 0; w--)
        {
            path[w] = selected;
            if (w > 0) selected = backtrack[w,selected];
        }
        return path;
    }

    private static bool WindowMaxima(double[] scores, int[] winners, int[] queue,
        double step, double guard, int direction)
    {
        int first = direction == 1 ? 0 : scores.Length - 1;
        int head = 0, tail = 0;
        double slope = step * direction;
        for (int rank = 0; rank < scores.Length; rank++)
        {
            int index = first + rank * direction;
            if (tail > head && (index - queue[head]) * direction > Neighborhood) head++;
            double key = scores[index] + slope * index;
            while (tail > head)
            {
                int last = queue[tail - 1];
                double diff = key - (scores[last] + slope * last);
                if (Math.Abs(diff) <= guard) return false;
                if (diff < 0) break;
                tail--;
            }
            queue[tail++] = index;
            winners[index] = queue[head];
        }
        return true;
    }

    private static int Best(double[] values)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++)
            if (values[i] > values[best]) best = i;
        return best;
    }
}
