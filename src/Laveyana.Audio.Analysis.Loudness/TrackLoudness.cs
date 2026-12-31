namespace Laveyana.Audio.Playback;

public sealed record LoudnessPoint(long EndFrame, float Lufs);

/// <summary>48 kHz stereo BS.1770-style loudness. Sample peak is NOT true peak.</summary>
public sealed record TrackLoudness(float? IntegratedLufs, float? SamplePeakDbfs, float? LoudnessRange,
    LoudnessPoint[] ShortTerm)
{
    public const int Version = 1;
    internal const int ShortTermWindowFrames = 3 * 48000;

    /// <summary>Measured three-second window containing the requested frame,
    /// closest by center (earlier on ties). No extrapolation across missing
    /// coverage; -120 LUFS denotes the stored measurement floor.</summary>
    public LoudnessPoint? ShortTermAt(long frame)
    {
        if (frame < 0 || ShortTerm is not { Length: > 0 } points) return null;
        const int half = ShortTermWindowFrames / 2;
        int lo = 0, hi = points.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (points[mid] is not { } point || point.EndFrame < ShortTermWindowFrames)
                return null;
            if (point.EndFrame - half < frame) lo = mid + 1;
            else hi = mid;
        }

        LoudnessPoint? before = lo > 0 ? points[lo - 1] : null;
        LoudnessPoint? after = lo < points.Length ? points[lo] : null;
        if (!Covers(before, frame)) before = null;
        if (!Covers(after, frame)) after = null;
        if (before is null) return after;
        if (after is null) return before;
        return frame - (before.EndFrame - half) <= after.EndFrame - half - frame ? before : after;
    }

    private static bool Covers(LoudnessPoint? point, long frame) =>
        point is { EndFrame: >= ShortTermWindowFrames } &&
        frame >= point.EndFrame - ShortTermWindowFrames && frame < point.EndFrame &&
        float.IsFinite(point.Lufs) && point.Lufs is >= -120 and <= 20;
    public float? RecommendedGainDb(float targetLufs = -14)
    {
        if (IntegratedLufs is not float integrated || SamplePeakDbfs is not float peak ||
            !float.IsFinite(integrated) || !float.IsFinite(peak) || !float.IsFinite(targetLufs)) return null;
        // At most 6 dB boost and 3 dB sample-peak headroom. Not a limiter
        // or an inter-sample peak guarantee; opt-in playback uses this gain.
        return Math.Min(Math.Clamp(targetLufs - integrated, -30, 6), -3 - peak);
    }

    public bool IsValid(long frames) =>
        Valid(IntegratedLufs, -70, 20) && Valid(SamplePeakDbfs, -1000, 20) &&
        Valid(LoudnessRange, 0, 100) && ShortTerm is { Length: <= 86400 } &&
        OrderedShortTerm(frames);

    private bool OrderedShortTerm(long frames)
    {
        long previous = 0;
        foreach (var point in ShortTerm)
        {
            if (point is null || point.EndFrame <= previous || point.EndFrame > frames ||
                !float.IsFinite(point.Lufs) || point.Lufs is < -120 or > 20) return false;
            previous = point.EndFrame;
        }
        return true;
    }

    private static bool Valid(float? value, float low, float high) =>
        value is null || float.IsFinite(value.Value) && value.Value >= low && value.Value <= high;
}
