using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckDiscretePhaseCosts()
    {
        const int bins = RhythmJointDecoder.PhaseCount;
        for (int source = 0; source < bins; source++)
            for (int target = 0; target < bins; target++)
            {
                double delta = (target - source) / (double)bins;
                double reference = .35 * Math.Abs(delta - Math.Floor(delta + .5));
                Require(BitConverter.DoubleToInt64Bits(reference) ==
                    BitConverter.DoubleToInt64Bits(RhythmJointDecoder.DiscretePhaseCost(target, source)),
                    "Circular phase normalization changed a lattice transition.");
            }
    }
}
