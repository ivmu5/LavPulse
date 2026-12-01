using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckAuditFirWindow()
    {
        const int order = 63;
        var random = new Random(739);
        var kernel = Enumerable.Range(0, order).Select(_ => random.NextDouble() / order - .005).ToArray();
        var stereoLeft = Enumerable.Range(0, order * 2).Select(_ => random.NextDouble() * 2 - 1).ToArray();
        var stereoRight = Enumerable.Range(0, order * 2).Select(_ => random.NextDouble() * 2 - 1).ToArray();
        for (int i = 0; i < order; i++)
        {
            double left = 0, right = 0;
            for (int k = 0; k < order; k++)
            {
                left += kernel[k] * stereoLeft[i + k];
                right += kernel[k] * stereoRight[i + k];
            }
            var (actualLeft, actualRight) = RhythmAuditFlux.FilterWindow(stereoLeft.AsSpan(i, order),
                stereoRight.AsSpan(i, order), kernel);
            Require(Math.Abs(actualLeft-left) < 1e-14 && Math.Abs(actualRight-right) < 1e-14,
                "Vectorized stereo FIR changed the filter output.");
        }
        Console.WriteLine("OK: audit stereo FIR window agrees with scalar convolution.");
    }
}
