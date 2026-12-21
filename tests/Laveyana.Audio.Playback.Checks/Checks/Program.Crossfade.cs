using Laveyana.Audio.Processing.Transitions;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckCrossfadeVectorParity()
    {
        var random = new Random(294);
        foreach (int fadeLength in new[] { 2, 7, 17, 509, 1027, 576000 })
        {
            int frames = Math.Min(1023, fadeLength);
            foreach (int start in new[] { 0, (fadeLength - frames) / 2, fadeLength - frames })
            {
                var output = Enumerable.Range(0, 2 * frames).Select(_ => 2 * random.NextSingle() - 1).ToArray();
                var input = Enumerable.Range(0, output.Length).Select(_ => 2 * random.NextSingle() - 1).ToArray();
                var expected = (float[])output.Clone();
                for (int frame = 0; frame < frames; frame++)
                {
                    var (enter, leave) = HyperbolicFade.Gains((float)(start + frame) / (fadeLength - 1));
                    int i = 2 * frame;
                    expected[i] = expected[i] * leave + input[i] * enter;
                    expected[i + 1] = expected[i + 1] * leave + input[i + 1] * enter;
                }

                HyperbolicFade.Mix(output, input, start, fadeLength);
                for (int i = 0; i < output.Length; i++)
                    Require(BitConverter.SingleToInt32Bits(expected[i]) == BitConverter.SingleToInt32Bits(output[i]),
                        $"Crossfade arithmetic changed at {fadeLength}/{start}/{i}.");
            }
        }
    }
}
