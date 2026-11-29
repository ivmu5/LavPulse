using System.Numerics;

namespace Laveyana.Audio.Playback;

internal static class HyperbolicFade
{
    private const float Curvature = 2.5f;
    private static readonly Vector<float> StereoOffsets = CreateStereoOffsets();

    /// <summary>Returns mirrored gain coefficients with constant combined power across a transition.</summary>
    public static (float Incoming, float Outgoing) Gains(float progress)
    {
        float incoming = Weight(progress);
        float outgoing = Weight(1 - progress);
        float scale = 1 / MathF.Sqrt(incoming * incoming + outgoing * outgoing);
        return (incoming * scale, outgoing * scale);
    }

    /// <summary>Mixes independent stereo frames with the same curve as Gains.</summary>
    internal static void Mix(Span<float> outgoing, ReadOnlySpan<float> incoming, int fadePosition, int fadeLength)
    {
        int sample = 0;
        float denominator = fadeLength - 1;
        if (Vector.IsHardwareAccelerated)
        {
            int width = Vector<float>.Count;
            var duration = new Vector<float>(denominator);
            var curve = new Vector<float>(Curvature);
            var bend = new Vector<float>(Curvature - 1);
            for (; sample <= outgoing.Length - width; sample += width)
            {
                // Fade positions are bounded to 576000 frames. The broadcast
                // and lane offsets therefore give the same float as the scalar index.
                var progress = (new Vector<float>(fadePosition + sample / 2) + StereoOffsets) / duration;
                var rest = Vector<float>.One - progress;
                var enter = progress / (curve - bend * progress);
                var leave = rest / (curve - bend * rest);
                var scale = Vector<float>.One / Vector.SquareRoot(enter * enter + leave * leave);
                var first = new Vector<float>(outgoing[sample..]) * (leave * scale);
                var second = new Vector<float>(incoming[sample..]) * (enter * scale);
                (first + second).CopyTo(outgoing[sample..]);
            }
        }
        for (; sample < outgoing.Length; sample += 2)
        {
            float progress = (fadePosition + sample / 2) / denominator;
            (float enter, float leave) = Gains(progress);
            outgoing[sample] = outgoing[sample] * leave + incoming[sample] * enter;
            outgoing[sample + 1] = outgoing[sample + 1] * leave + incoming[sample + 1] * enter;
        }
    }

    private static Vector<float> CreateStereoOffsets()
    {
        Span<float> offsets = stackalloc float[Vector<float>.Count];
        for (int lane = 0; lane < offsets.Length; lane++)
            offsets[lane] = lane / 2;
        return new Vector<float>(offsets);
    }

    /// <summary>Shifts more of the gain change toward the middle of the fade.</summary>
    private static float Weight(float progress) => progress / (Curvature - (Curvature - 1) * progress);
}
