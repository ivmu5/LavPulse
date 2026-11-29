using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckLinearLagDots()
    {
        var random = new Random(23);
        foreach (int length in new[] { 1, 15, 79, 451, 600 })
        {
            var signal = Enumerable.Range(0, length).Select(i =>
                Math.ScaleB(random.NextDouble() - .5, i % 15 - 9)).ToArray();
            var measured = new double[Math.Min(length, 77)];
            foreach (int firstLag in new[] { 0, 1, 12 })
            {
                RhythmLagDotProducts.Measure(signal, measured, firstLag, default);
                for (int lag = firstLag; lag < measured.Length; lag++)
                {
                    double expected = 0;
                    for (int i = 0; i < signal.Length - lag; i++)
                        expected += signal[i] * signal[i + lag];
                    Require(BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(measured[lag]),
                        $"Batched autocorrelation changed an ordered dot product, length {length}, lag {lag}.");
                }
            }
        }
    }
}
