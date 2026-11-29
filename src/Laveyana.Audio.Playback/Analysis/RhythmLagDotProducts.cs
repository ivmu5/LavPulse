using System.Numerics;

namespace Laveyana.Audio.Playback;

/// <summary>Linear autocorrelation of an already centered band.</summary>
internal static class RhythmLagDotProducts
{
    internal static void Measure(ReadOnlySpan<double> band, Span<double> dots, int firstLag, CancellationToken token)
    {
        int lag = firstLag;
        if (Vector.IsHardwareAccelerated)
        {
            int width = Vector<double>.Count;
            for (; lag <= dots.Length - width; lag += width)
            {
                token.ThrowIfCancellationRequested();
                // Each lane accumulates a separate lag in the original sample
                // order. Only the shorter tail differs across the lanes.
                var sum = Vector<double>.Zero;
                int commonEnd = Math.Max(0, band.Length - lag - width + 1);
                for (int i = 0; i < commonEnd; i++)
                    sum += new Vector<double>(band[i]) * new Vector<double>(band[(i + lag)..]);
                sum.CopyTo(dots[lag..]);
                for (int j = lag; j < lag + width - 1; j++)
                    for (int i = commonEnd; i < band.Length - j; i++)
                        dots[j] += band[i] * band[i + j];
            }
        }

        for (; lag < dots.Length; lag++)
        {
            token.ThrowIfCancellationRequested();
            double sum = 0;
            for (int i = 0; i < band.Length - lag; i++)
                sum += band[i] * band[i + lag];
            dots[lag] = sum;
        }
    }
}
