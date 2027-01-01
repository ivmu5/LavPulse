using System.Diagnostics;

namespace Laveyana.Audio.Playback;

/// <summary>One observed automatic transition outcome while intelligent automix is enabled.</summary>
/// <remarks>Planning rejections report the deepest failed gate of any considered candidate.
/// Runtime rejections explain why a retained plan was not applied.</remarks>
public enum IntelligentAutoMixStartReason
{
    NoPreparedPlan = 0,
    Aligned = 1,
    UnsupportedOverlap = 2,
    MissingOrInvalidGrid = 3,
    DistantIntro = 4,
    NoBoundedAnchor = 5,
    InsufficientPairs = 6,
    WeakLocalRhythm = 7,
    IncompatibleTempo = 8,
    UnmeteredBoundary = 9,
    PhaseMismatch = 10,
    HarmonyClash = 11,
    SpeedChanged = 12,
    RhythmChanged = 13,
    SuccessorAdvanced = 14,
    SuccessorTooShort = 15,
    MissedBoundary = 16,
    SuccessorNotReadyAtBoundary = 17,
    OverlapChanged = 18
}

public readonly record struct IntelligentAutoMixReasonCount(IntelligentAutoMixStartReason Reason, long Count);

/// <summary>Numeric transition start and optional queue-completion evidence, not a perceptual quality measurement.
/// Planned fields are null without a retained candidate and may describe a rejected stale plan.
/// Frame coordinates refer to canonical source PCM; the overlap is measured in output frames.</summary>
public readonly record struct IntelligentAutoMixStart(
    long TraceSequence, long StartSequence, long TimestampTicks, IntelligentAutoMixStartReason Reason,
    int ConfiguredFadeFrames, int ActualFadeFrames, long OutgoingTotalFrames, long OutgoingStartFrame,
    long IncomingStartFrame, double Speed, bool WaitedForAlignedSuccessor,
    int? PlannedFadeFrames, int? PlannedMatchedBeats, double? PlannedMeanPhaseErrorFrames,
    long? PlannedMaximumPhaseErrorFrames, double? PlannedOutgoingBpm, double? PlannedIncomingBpm,
    double? PlannedSelectionScore, bool? PlannedOutgoingAccepted, bool? PlannedIncomingAccepted)
{
    /// <summary>Silence-substituted output frames between this start and its observed
    /// queue promotion. Null means no completion was recorded, not zero gaps.</summary>
    public long? CompletedReplacedFrames { get; init; }
    /// <summary>Starved render segments over the same completed overlap.</summary>
    public long? CompletedStarvedReads { get; init; }
    public bool CompletionObserved => CompletedReplacedFrames.HasValue;
    public bool Manual { get; init; }
    public bool Enhanced { get; init; }
    public long? PlannedStartFrame { get; init; }
    public long? PlannedIncomingStartFrame { get; init; }
    public double? PlannedIncomingRate { get; init; }
    public double? PlannedOutgoingRate { get; init; }
    public bool MasterTempo { get; init; }
    public int? PlannedOutgoingStride { get; init; }
    public int? PlannedIncomingStride { get; init; }
    public double AppliedIncomingRate { get; init; }
    public bool PreparedAudioReady { get; init; }
}

/// <summary>A coherent session-lifetime counter snapshot and bounded, opt-in recent trace.
/// Returned arrays belong to the caller. TraceCount counts recorded starts, not all transitions.</summary>
public sealed record IntelligentAutoMixDiagnostics(long AlignedStarted, long FallbackStarted,
    IntelligentAutoMixReasonCount[] Reasons, long TraceCount, long TraceClearedThrough,
    long CapturedTimestampTicks, IntelligentAutoMixStart[] RecentStarts);

/// <summary>A single render writer publishes at a start and its observed completion. Readers retry outside rendering;
/// recording never waits for a reader, allocates a trace entry or stores tracks, paths or PCM.</summary>
internal sealed class IntelligentAutoMixTrace
{
    internal const int HistoryCapacity = 64;
    private readonly long[] _reasons = new long[(int)IntelligentAutoMixStartReason.OverlapChanged + 1];
    private readonly IntelligentAutoMixStart[] _recent = new IntelligentAutoMixStart[HistoryCapacity];
    private long _stamp, _aligned, _fallback, _traced, _clearedThrough;
    private bool _traceEnabled;

    internal void SetTraceEnabled(bool enabled) => Volatile.Write(ref _traceEnabled, enabled);

    internal void ClearTrace()
    {
        // A control-side watermark avoids mutating the render-owned ring.
        // Old slots become inaccessible and are naturally overwritten.
        long through = Volatile.Read(ref _traced);
        while (true)
        {
            long cleared = Volatile.Read(ref _clearedThrough);
            if (cleared >= through || Interlocked.CompareExchange(ref _clearedThrough, through, cleared) == cleared) return;
        }
    }

    internal long Record(IntelligentAutoMixStartReason reason, int configuredFrames, int actualFrames,
        long outgoingTotalFrames, long outgoingStartFrame, long incomingStartFrame, double speed,
        bool waitedForAlignedSuccessor, IntelligentAutoMixPlan? plan, bool outgoingAccepted, bool incomingAccepted,
        bool manual = false, double appliedIncomingRate = 1, bool preparedAudioReady = true, bool masterTempo = false)
    {
        long stamp = Interlocked.Increment(ref _stamp);
        try
        {
            _reasons[(int)reason]++;
            if (reason == IntelligentAutoMixStartReason.Aligned) _aligned++;
            else _fallback++;
            if (!Volatile.Read(ref _traceEnabled)) return 0;
            long sequence = _traced + 1;
            Volatile.Write(ref _traced, sequence);
            _recent[(int)((sequence - 1) % HistoryCapacity)] = new(sequence, _aligned + _fallback,
                Stopwatch.GetTimestamp(), reason, configuredFrames, actualFrames, outgoingTotalFrames,
                outgoingStartFrame, incomingStartFrame, speed, waitedForAlignedSuccessor,
                plan?.FadeFrames, plan?.MatchedBeats, plan?.MeanPhaseErrorFrames, plan?.MaximumPhaseErrorFrames,
                plan?.OutgoingBpm, plan?.IncomingBpm, plan?.SelectionScore,
                plan is null ? null : outgoingAccepted, plan is null ? null : incomingAccepted)
            {
                Manual = manual, Enhanced = plan?.Enhanced == true, MasterTempo = masterTempo,
                PlannedOutgoingRate = plan?.OutgoingRate,
                PlannedStartFrame = plan?.Preview?.SelectedStartFrame, PlannedIncomingRate = plan?.IncomingRate,
                PlannedIncomingStartFrame = plan?.IncomingStartFrame,
                PlannedOutgoingStride = plan?.OutgoingStride, PlannedIncomingStride = plan?.IncomingStride,
                AppliedIncomingRate = appliedIncomingRate, PreparedAudioReady = preparedAudioReady
            };
            return sequence;
        }
        finally { Volatile.Write(ref _stamp, stamp + 1); }
    }

    // Single render writer; update only the same retained start, once. A
    // cleared, overwritten or disabled trace never gains a new visible row.
    internal void RecordCompletion(long sequence, long replacedFrames, long starvedReads)
    {
        if (sequence <= 0 || !Volatile.Read(ref _traceEnabled) ||
            sequence <= Volatile.Read(ref _clearedThrough)) return;
        int index = (int)((sequence - 1) % HistoryCapacity);
        var entry = _recent[index];
        if (entry.TraceSequence != sequence || entry.CompletionObserved) return;
        long stamp = Interlocked.Increment(ref _stamp);
        try
        {
            _recent[index] = entry with { CompletedReplacedFrames = replacedFrames,
                CompletedStarvedReads = starvedReads };
        }
        finally { Volatile.Write(ref _stamp, stamp + 1); }
    }

    internal (long AlignedStarted, long FallbackStarted) ReadCounts()
    {
        var spin = new SpinWait();
        while (true)
        {
            long stamp = Volatile.Read(ref _stamp);
            if ((stamp & 1) == 0)
            {
                var result = (Volatile.Read(ref _aligned), Volatile.Read(ref _fallback));
                Thread.MemoryBarrier();
                if (stamp == Volatile.Read(ref _stamp)) return result;
            }
            spin.SpinOnce();
        }
    }

    internal IntelligentAutoMixDiagnostics ReadSnapshot()
    {
        var reasons = new IntelligentAutoMixReasonCount[_reasons.Length];
        var spin = new SpinWait();
        while (true)
        {
            long stamp = Volatile.Read(ref _stamp);
            if ((stamp & 1) == 0)
            {
                long aligned = Volatile.Read(ref _aligned), fallback = Volatile.Read(ref _fallback);
                long traced = Volatile.Read(ref _traced), cleared = Volatile.Read(ref _clearedThrough);
                int count = (int)Math.Clamp(traced - cleared, 0, HistoryCapacity);
                var recent = new IntelligentAutoMixStart[count];
                for (int i = 0; i < reasons.Length; i++)
                    reasons[i] = new((IntelligentAutoMixStartReason)i, Volatile.Read(ref _reasons[i]));
                for (int i = 0; i < count; i++)
                    recent[i] = _recent[(int)((traced - count + i) % HistoryCapacity)];
                Thread.MemoryBarrier();
                if (stamp == Volatile.Read(ref _stamp) && cleared == Volatile.Read(ref _clearedThrough) && cleared <= traced)
                    return new(aligned, fallback, reasons, traced, cleared, Stopwatch.GetTimestamp(), recent);
            }
            spin.SpinOnce();
        }
    }
}



