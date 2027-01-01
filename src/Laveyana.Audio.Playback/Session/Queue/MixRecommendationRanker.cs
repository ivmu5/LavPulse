namespace Laveyana.Audio.Playback;

/// <summary>Advisory evidence from the production overlap planner. No PCM is opened or prepared.</summary>
public readonly record struct MixRecommendationAssessment(IntelligentAutoMixStartReason Reason,
    double Score = 0, double OutgoingBpm = 0, double IncomingBpm = 0, double IncomingRate = 1,
    long IncomingStartFrame = 0, long OutgoingStartFrame = 0, int MatchedBeats = 0,
    int OutgoingStride = 1, int IncomingStride = 1)
{
    public bool IsEligible => Reason == IntelligentAutoMixStartReason.Aligned;
}

public static class MixRecommendationRanker
{
    /// <summary>Uses the same production planner as playback, including local rhythm, phase and harmony gates.</summary>
    public static MixRecommendationAssessment Assess(CachedTrack outgoing, CachedTrack incoming,
        int crossfadeMilliseconds, double? targetBpm = null, double outgoingRate = 1, bool masterTempo = false)
    {
        ArgumentNullException.ThrowIfNull(outgoing);
        ArgumentNullException.ThrowIfNull(incoming);
        if (ReferenceEquals(outgoing, incoming) || crossfadeMilliseconds is < 1000 or > 12000 ||
            !double.IsFinite(outgoingRate) || outgoingRate <= 0)
            return new(IntelligentAutoMixStartReason.UnsupportedOverlap);
        var plan = IntelligentAutoMixPlanner.PlanEnhanced(outgoing, incoming, outgoing.EffectiveRhythm,
            incoming.EffectiveRhythm, PlaybackFormat.SampleRate * crossfadeMilliseconds / 1000, null,
            out var reason, outgoingRate, masterTempo);
        if (plan is null) return new(reason);

        // A known session tempo favors less long-term time stretching; fold
        // equivalent half/double-tempo interpretations instead of treating them as distant.
        double score = plan.SelectionScore;
        if (targetBpm is > 0 and var target && double.IsFinite(target))
        {
            double ratio = plan.IncomingBpm / target;
            double distance = Math.Min(Math.Abs(Math.Log2(ratio)),
                Math.Min(Math.Abs(Math.Log2(ratio * 2)), Math.Abs(Math.Log2(ratio / 2))));
            score -= .35 * distance;
        }
        return new(reason, score, plan.OutgoingBpm, plan.IncomingBpm, plan.IncomingRate,
            plan.IncomingStartFrame, plan.StartFrame, plan.MatchedBeats, plan.OutgoingStride, plan.IncomingStride);
    }

    /// <summary>Assesses an analyzed but not decoded track. The descriptor never takes ownership of a PCM file.</summary>
    public static MixRecommendationAssessment Assess(CachedTrack outgoing, TrackWaveform waveform,
        TrackBeatGrid? accepted, int crossfadeMilliseconds, double? targetBpm = null,
        double outgoingRate = 1, bool masterTempo = false)
    {
        ArgumentNullException.ThrowIfNull(waveform);
        var descriptor = new CachedTrack("recommendation", string.Empty, waveform);
        if (accepted is not null) descriptor.TrySetAcceptedRhythm(accepted);
        return Assess(outgoing, descriptor, crossfadeMilliseconds, targetBpm, outgoingRate, masterTempo);
    }
}
