namespace Laveyana.Audio.Playback;

/// <summary>A control-path decision bound to the exact rhythm snapshots used to plan it.</summary>
internal sealed record IntelligentAutoMixPlan(TrackBeatGrid OutgoingRhythm, TrackBeatGrid IncomingRhythm,
    int FadeFrames, int MatchedBeats, double MeanPhaseErrorFrames, double SelectionScore)
{
    internal double OutgoingBpm { get; init; }
    internal double IncomingBpm { get; init; }
    internal long MaximumPhaseErrorFrames { get; init; }
    internal IntelligentAutoMixPreview? Preview { get; init; }

    internal bool IsCurrent(CachedTrack outgoing, CachedTrack incoming) =>
        ReferenceEquals(OutgoingRhythm, outgoing.EffectiveRhythm) &&
        ReferenceEquals(IncomingRhythm, incoming.EffectiveRhythm);
}

/// <summary>
/// Conservative, unwarped phase alignment within the configured maximum tail crossfade.
/// Incoming PCM always starts at frame zero and the outgoing track still reaches its end.
/// </summary>
internal static class IntelligentAutoMixPlanner
{
    private const int Rate = PlaybackFormat.SampleRate;
    private const int MaximumPairs = 64;
    private const int MaximumCandidates = 16;
    private const int PhaseToleranceFrames = Rate * 35 / 1000;
    private const double MaximumTempoDifference = .035;

    internal static IntelligentAutoMixPlan? Plan(CachedTrack outgoing, CachedTrack incoming,
        TrackBeatGrid? outGrid, TrackBeatGrid? inGrid, int maximumFadeFrames) =>
        Plan(outgoing, incoming, outGrid, inGrid, maximumFadeFrames, out _);

    internal static IntelligentAutoMixPlan? Plan(CachedTrack outgoing, CachedTrack incoming,
        TrackBeatGrid? outGrid, TrackBeatGrid? inGrid, int maximumFadeFrames, out IntelligentAutoMixStartReason rejection) =>
        PlanCore(outgoing, incoming, outGrid, inGrid, maximumFadeFrames, false, out rejection);

    // Offline R16 ablation only. Playback must continue to call Plan; the
    // centered alternative is not a user-facing option or an acceptance gate.
    internal static IntelligentAutoMixPlan? PlanCenteredForResearch(CachedTrack outgoing, CachedTrack incoming,
        TrackBeatGrid? outGrid, TrackBeatGrid? inGrid, int maximumFadeFrames, out IntelligentAutoMixStartReason rejection) =>
        PlanCore(outgoing, incoming, outGrid, inGrid, maximumFadeFrames, true, out rejection);

    private static IntelligentAutoMixPlan? PlanCore(CachedTrack outgoing, CachedTrack incoming,
        TrackBeatGrid? outGrid, TrackBeatGrid? inGrid, int maximumFadeFrames, bool centerPhase,
        out IntelligentAutoMixStartReason rejection)
    {
        long end = outgoing.Waveform.TotalFrames;
        long inEnd = incoming.Waveform.TotalFrames;
        // Do not alter the existing short-track, disabled-fade or short-successor policy.
        if (maximumFadeFrames < Rate || maximumFadeFrames > 12 * Rate ||
            end <= maximumFadeFrames || inEnd <= maximumFadeFrames)
        {
            rejection = IntelligentAutoMixStartReason.UnsupportedOverlap;
            return null;
        }
        if (outGrid is null || inGrid is null ||
            !outgoing.CanUseAcceptedRhythm(outGrid) || !incoming.CanUseAcceptedRhythm(inGrid))
        {
            rejection = IntelligentAutoMixStartReason.MissingOrInvalidGrid;
            return null;
        }

        var outBeats = outGrid.BeatFrames;
        var inBeats = inGrid.BeatFrames;
        long firstIncoming = inBeats[0];
        // Never skip an intro or claim an alignment on a distant/unsupported first beat.
        if (firstIncoming > Math.Min(Rate * 3 / 4, maximumFadeFrames / 3))
        {
            rejection = IntelligentAutoMixStartReason.DistantIntro;
            return null;
        }

        bool outAccepted = !ReferenceEquals(outGrid, outgoing.Waveform.Rhythm);
        bool inAccepted = !ReferenceEquals(inGrid, incoming.Waveform.Rhythm);
        long nominal = end - maximumFadeFrames;
        int maximumShift = Math.Min(Rate, maximumFadeFrames / 3);
        long lastStart = nominal + maximumShift;
        long firstAnchor = nominal + firstIncoming;
        int first = LowerBound(outBeats, firstAnchor);
        int last = LowerBound(outBeats, lastStart + firstIncoming + 1);
        // No unbounded candidate search, even on an unusual cached grid.
        if (last <= first || last - first > MaximumCandidates)
        {
            rejection = IntelligentAutoMixStartReason.NoBoundedAnchor;
            return null;
        }

        // Compatibilities borrow immutable collections. Strip independently
        // unreadable profile portions once, outside the realtime path.
        var outWave = outgoing.Waveform with { Rhythm = outGrid,
            MusicProfile = outgoing.Waveform.MusicProfile?.RecoverValidFeatures(end) };
        var inWave = incoming.Waveform with { Rhythm = inGrid,
            MusicProfile = incoming.Waveform.MusicProfile?.RecoverValidFeatures(inEnd) };
        IntelligentAutoMixPlan? best = null;
        Span<long> candidateStarts = stackalloc long[MaximumCandidates];
        int candidateCount = 0;
        // Report the deepest gate reached by any candidate, not an arbitrary
        // first rejection. This is diagnostic evidence, not a new ranking rule.
        rejection = IntelligentAutoMixStartReason.InsufficientPairs;
        for (int anchor = first; anchor < last; anchor++)
        {
            long start = outBeats[anchor] - firstIncoming;
            int fade = (int)(end - start);
            if (fade < Rate || fade > maximumFadeFrames) continue;
            int inCount = LowerBound(inBeats, fade);
            int outCount = outBeats.Length - anchor;
            int pairs = Math.Min(inCount, outCount);
            if (pairs < 4 || pairs > MaximumPairs || Math.Abs(inCount - outCount) > 1) continue;

            long outLast = outBeats[anchor + pairs - 1];
            long inLast = inBeats[pairs - 1];
            rejection = Furthest(rejection, IntelligentAutoMixStartReason.WeakLocalRhythm);
            if (!MixRhythmEvidence.TrySupportedTempo(outGrid, outAccepted, anchor, anchor + pairs - 1, out double outBpm) ||
                !MixRhythmEvidence.TrySupportedTempo(inGrid, inAccepted, 0, pairs - 1, out double inBpm))
                continue;
            rejection = Furthest(rejection, IntelligentAutoMixStartReason.IncompatibleTempo);
            if (Math.Abs(outBpm / inBpm - 1) > MaximumTempoDifference) continue;

            rejection = Furthest(rejection, IntelligentAutoMixStartReason.UnmeteredBoundary);
            double period = Rate * 60d / inBpm;
            // Do not align a late beat after an unrelated introductory passage,
            // or rely on a few beats followed by a long unmetered tail.
            if (firstIncoming > period * 1.1 || fade - inLast > period * 1.25 ||
                end - outLast > period * 1.25 || anchor - LowerBound(outBeats, start) > 1)
                continue;

            rejection = Furthest(rejection, IntelligentAutoMixStartReason.PhaseMismatch);
            double tolerance = Math.Min(PhaseToleranceFrames, period * .10);
            bool aligned = TryPhaseFit(outBeats, inBeats, anchor, pairs, start, tolerance,
                out double meanError, out long maxError);
            if (centerPhase && TryCenteredStart(outBeats, inBeats, anchor, pairs, inCount, start,
                    nominal, lastStart, end, period, tolerance, out long centered) &&
                TryPhaseFit(outBeats, inBeats, anchor, pairs, centered, tolerance,
                    out double centeredMean, out long centeredMaximum) &&
                (!aligned || PhaseCost(centeredMean, centered, tolerance, nominal, maximumShift) <
                    PhaseCost(meanError, start, tolerance, nominal, maximumShift)))
            {
                // Both candidates have identical beat membership and local
                // feature probes; the normal ranking still chooses the best.
                aligned = true;
                start = centered;
                fade = (int)(end - start);
                meanError = centeredMean;
                maxError = centeredMaximum;
            }
            if (!aligned) continue;

            // Check the whole shared span at three observed beats. A known
            // harmonic clash rejects a candidate; unknown features confer no
            // artificial confidence. Tempo still requires direct 1:1 phase.
            rejection = Furthest(rejection, IntelligentAutoMixStartReason.HarmonyClash);
            double compatibility = 0;
            bool clash = false;
            for (int probe = 0; probe < 3; probe++)
            {
                int i = probe * (pairs - 1) / 2;
                long outFrame = outBeats[anchor + i], inFrame = inBeats[i];
                var match = MixCompatibilityAnalyzer.Compare(outWave, outFrame, inWave, inFrame);
                if (match.Harmony is float h)
                {
                    if (h < .5f) { clash = true; break; }
                    compatibility += .12 * h;
                }
                if (match.Energy is float energy) compatibility += .08 * energy;
                if (match.LocalLoudnessDeltaDb is float db)
                    compatibility -= .04 * Math.Min(Math.Abs(db) / 12d, 1);
                compatibility -= .12 * DenseOverlap(outWave.MusicProfile, outFrame, inWave.MusicProfile, inFrame);
            }
            if (clash) continue;

            // Current meter belongs to the machine rhythm only. Accepted
            // overlays can invalidate bar alignment, so do not borrow it.
            double meter = outAccepted || inAccepted ? 0 :
                MeterPreference(outWave.MusicProfile, inWave.MusicProfile, outBeats, anchor, inBeats, pairs);
            // Prefer a longer transition when evidence is otherwise equal.
            // These are ranking heuristics, not calibrated acceptance probabilities.
            double score = 1 - meanError / tolerance + compatibility / 3 + meter -
                .15 * (start - nominal) / Math.Max(1, maximumShift);
            // Only candidates passing the same production gates are displayed.
            if (!centerPhase) candidateStarts[candidateCount++] = start;
            if (best is null || score > best.SelectionScore)
                best = new(outGrid, inGrid, fade, pairs, meanError, score)
                {
                    OutgoingBpm = outBpm, IncomingBpm = inBpm, MaximumPhaseErrorFrames = maxError
                };
        }
        if (best is not null)
        {
            rejection = IntelligentAutoMixStartReason.Aligned;
            if (!centerPhase)
                best = best with { Preview = new(outgoing, incoming, end - best.FadeFrames, end,
                    candidateStarts[..candidateCount].ToArray()) };
        }
        return best;

        static IntelligentAutoMixStartReason Furthest(IntelligentAutoMixStartReason first,
            IntelligentAutoMixStartReason second) => (int)first >= (int)second ? first : second;
    }

    private static double PhaseCost(double meanError, long start, double tolerance, long nominal, int maximumShift) =>
        meanError / tolerance + .15 * (start - nominal) / Math.Max(1, maximumShift);

    private static bool TryPhaseFit(long[] outgoing, long[] incoming, int anchor, int pairs, long start,
        double tolerance, out double meanError, out long maximumError)
    {
        meanError = 0;
        maximumError = 0;
        for (int i = 0; i < pairs; i++)
        {
            long error = Math.Abs(outgoing[anchor + i] - (start + incoming[i]));
            if (error > tolerance) return false;
            meanError += error;
            maximumError = Math.Max(maximumError, error);
        }
        meanError /= pairs;
        return meanError <= tolerance * .55;
    }

    /// <summary>
    /// Research-only constrained L1 phase fit for the already admitted anchor
    /// and exact paired beats. No new candidate region, skipped intro, stretched
    /// PCM, wider error tolerance or changed overlap beat membership is allowed.
    /// </summary>
    private static bool TryCenteredStart(long[] outgoing, long[] incoming, int anchor, int pairs,
        int incomingCount, long anchoredStart, long nominal, long lastStart, long end, double period,
        double tolerance, out long centered)
    {
        centered = anchoredStart;
        long minimum = nominal, maximum = Math.Min(lastStart, end - Rate);

        // Keeping the same realized overlap beat membership is essential: a
        // small displacement must not count an outgoing beat that already
        // sounded or drop/add an incoming beat at the exclusive fade endpoint.
        int outgoingFirst = LowerBound(outgoing, anchoredStart);
        if (outgoingFirst > 0) minimum = Math.Max(minimum, outgoing[outgoingFirst - 1] + 1);
        maximum = Math.Min(maximum, outgoing[outgoingFirst]);
        if (incomingCount < incoming.Length) minimum = Math.Max(minimum, end - incoming[incomingCount]);
        maximum = Math.Min(maximum, end - incoming[incomingCount - 1] - 1);
        minimum = Math.Max(minimum, end - incoming[pairs - 1] - (long)Math.Floor(period * 1.25));

        // For each pair, the desired start is outgoingBeat - incomingBeat.
        // Intersect all per-beat maximum-error intervals before minimizing
        // the sum of absolute errors. The lower median prefers the longer
        // overlap among equally good integer-frame L1 fits.
        Span<long> desired = stackalloc long[MaximumPairs];
        long limit = (long)Math.Floor(tolerance);
        for (int i = 0; i < pairs; i++)
        {
            long offset = outgoing[anchor + i] - incoming[i];
            desired[i] = offset;
            minimum = Math.Max(minimum, offset - limit);
            maximum = Math.Min(maximum, offset + limit);
        }
        if (minimum > maximum) return false;
        Span<long> offsets = desired[..pairs];
        offsets.Sort();
        centered = Math.Clamp(offsets[(pairs - 1) / 2], minimum, maximum);
        return centered != anchoredStart;
    }

    private static int LowerBound(long[] frames, long value)
    {
        int lo = 0, hi = frames.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (frames[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static double DenseOverlap(TrackMusicProfile? outgoing, long outFrame,
        TrackMusicProfile? incoming, long inFrame)
    {
        // Relative intensity and bass share can indicate a dense overlap,
        // not actual vocal presence or a calibrated masking measurement.
        var a = outgoing is { EnergyVersion: TrackMusicProfile.CurrentEnergyVersion }
            ? outgoing.EnergyAt(outFrame) : null;
        var b = incoming is { EnergyVersion: TrackMusicProfile.CurrentEnergyVersion }
            ? incoming.EnergyAt(inFrame) : null;
        double bass = a is not null && b is not null
            ? a.Energy * b.Energy * a.BassShare * b.BassShare : 0;
        bool highA = StructureKindAt(outgoing, outFrame) == MusicSectionKind.HighEnergy;
        bool highB = StructureKindAt(incoming, inFrame) == MusicSectionKind.HighEnergy;
        return Math.Min(1, bass + (highA && highB ? .25 : 0));
    }

    private static MusicSectionKind? StructureKindAt(TrackMusicProfile? profile, long frame)
    {
        if (profile is not { StructureVersion: TrackMusicProfile.CurrentStructureVersion }) return null;
        var sections = profile.Structure;
        int lo = 0, hi = sections.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (sections[mid].EndFrame <= frame) lo = mid + 1;
            else hi = mid;
        }
        return lo < sections.Length && sections[lo].StartFrame <= frame ? sections[lo].Kind : null;
    }

    private static double MeterPreference(TrackMusicProfile? outgoing, TrackMusicProfile? incoming,
        long[] outBeats, int anchor, long[] inBeats, int pairs)
    {
        var a = MeterAt(outgoing, outBeats[anchor]);
        var b = MeterAt(incoming, inBeats[0]);
        if (a is null || b is null || a.PulsesPerBar != b.PulsesPerBar ||
            outBeats[anchor + pairs - 1] >= a.EndFrame || inBeats[pairs - 1] >= b.EndFrame)
            return 0;
        int aligned = 0, observed = 0;
        for (int i = 0; i < pairs; i++)
        {
            bool ad = Array.BinarySearch(a.Downbeats, outBeats[anchor + i]) >= 0;
            bool bd = Array.BinarySearch(b.Downbeats, inBeats[i]) >= 0;
            if (!ad && !bd) continue;
            observed++;
            if (ad && bd) aligned++;
        }
        return observed == 0 ? 0 : .10 * (2d * aligned / observed - 1);
    }

    private static TrackMeterSection? MeterAt(TrackMusicProfile? profile, long frame)
    {
        if (profile is not { MeterVersion: TrackMusicProfile.CurrentMeterVersion }) return null;
        var meter = profile.Meter;
        int lo = 0, hi = meter.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (meter[mid].EndFrame <= frame) lo = mid + 1;
            else hi = mid;
        }
        return lo < meter.Length && meter[lo].StartFrame <= frame && meter[lo].Confidence >= .60f
            ? meter[lo] : null;
    }
}


