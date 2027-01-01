using Laveyana.Audio.Playback;

internal static partial class Program
{
    // Geometry-only controls: these are synthetic frame coordinates, not
    // tracks, recordings, independently annotated beats or listening tests.
    private static void CheckCenteredPhaseResearch()
    {
        const long total = 8L * Rate;
        const int fade = 2 * Rate;
        var outgoing = StudyTrack("out", MixTestRhythm(total, 6000), total);
        var slower = StudyTrack("slower", MixTestRhythm(total, 0, 24700), total);
        Require(Baseline(outgoing, slower, fade, out var reason) is null &&
            reason == IntelligentAutoMixStartReason.PhaseMismatch,
            "The controlled drift fixture no longer rejects the anchored fit.");
        var rescued = Centered(outgoing, slower, fade, out reason);
        Require(rescued is { FadeFrames: 91400, MatchedBeats: 4, MeanPhaseErrorFrames: 700,
                MaximumPhaseErrorFrames: 1400 } && reason == IntelligentAutoMixStartReason.Aligned,
            "Constrained center fit failed the known four-beat optimum.");
        CheckGeometry(outgoing, slower, rescued!, fade);

        var fasterAtZero = StudyTrack("faster-zero", MixTestRhythm(total, 0, 23300), total);
        Require(Centered(outgoing, fasterAtZero, fade, out _) is null,
            "A centered candidate counted an outgoing beat that occurred before the overlap.");
        var fasterWithIntro = StudyTrack("faster-intro", MixTestRhythm(total, 4000, 23300), total);
        var opposite = Centered(outgoing, fasterWithIntro, fade, out _);
        Require(opposite is not null && Baseline(outgoing, fasterWithIntro, fade, out _) is null,
            "Displacement in the opposite direction did not respect available intro geometry.");
        CheckGeometry(outgoing, fasterWithIntro, opposite!, fade);
        var atMaximum = StudyTrack("maximum", MixTestRhythm(total, 0), total);
        Require(Centered(atMaximum, slower, fade, out _) is null,
            "The centered alternative extended the user-selected maximum overlap.");

        var explicitlyAccepted = StudyTrack("accepted", MixTestRhythm(total, 0, 24700, .40f), total);
        Require(Centered(outgoing, explicitlyAccepted, fade, out _) is null &&
            explicitlyAccepted.TrySetAcceptedRhythm(explicitlyAccepted.Waveform.Rhythm),
            "An unaccepted weak grid was promoted, or explicit acceptance failed.");
        var acceptedPlan = Centered(outgoing, explicitlyAccepted, fade, out _);
        Require(acceptedPlan is not null &&
            ReferenceEquals(acceptedPlan.IncomingRhythm, explicitlyAccepted.AcceptedRhythm),
            "The research path did not use the explicitly accepted effective snapshot.");
        CheckGeometry(outgoing, explicitlyAccepted, acceptedPlan!, fade);
        Require(explicitlyAccepted.TrySetAcceptedRhythm(null) && !acceptedPlan!.IsCurrent(outgoing, explicitlyAccepted) &&
            Centered(outgoing, explicitlyAccepted, fade, out _) is null,
            "The reset accepted snapshot remained eligible for the experiment.");

        var diverging = MixTestRhythm(total, 0);
        long[] badBeats = [.. diverging.BeatFrames];
        badBeats[2] += 5000;
        var split = MixTestRhythm(total, 0);
        long boundary = split.BeatFrames[3];
        int remaining = split.BeatFrames.Length - 3;
        split = split with { Sections = [new(0, boundary, 120, .9f, 3, 3),
            new(boundary, total, 120, .9f, remaining, remaining)] };
        var predicted = MixTestRhythm(total, 0);
        foreach (var grid in new TrackBeatGrid?[]
        {
            null,
            MixTestRhythm(total, 0, 25000), // Outside the unchanged local tempo gate.
            MixTestRhythm(total, 0, 12000), // Octave only.
            MixTestRhythm(total, 0, confidence: .2f),
            MixTestRhythm(total, 72000),
            diverging with { BeatFrames = badBeats },
            split, // First four beats no longer fit one independently supported region.
            predicted with { BeatFrames = [], PredictedBeatFrames = predicted.BeatFrames, Sections = [] }
        })
        {
            var control = StudyTrack("control", grid, total);
            Require(Baseline(outgoing, control, fade, out _) is null &&
                Centered(outgoing, control, fade, out _) is null,
                "The experimental phase fit bypassed a negative-control gate.");
        }

        // Even a recovered geometric fit cannot waive the known key clash.
        var tonalA = new CachedTrack(outgoing.Name, outgoing.Path, outgoing.Waveform with
        { MusicalKey = new TrackMusicalKey(9, MusicalMode.Minor, .8f, .9f, .2f, 8, 10) });
        var tonalB = new CachedTrack(slower.Name, slower.Path, slower.Waveform with
        { MusicalKey = new TrackMusicalKey(1, MusicalMode.Minor, .8f, .9f, .2f, 8, 10) });
        Require(Centered(tonalA, tonalB, fade, out reason) is null &&
            reason == IntelligentAutoMixStartReason.HarmonyClash,
            "An improved phase fit bypassed the harmonic veto.");

        // Predetermined windows, clock offsets and tempo drift. Report
        // mechanical coverage only; this is not a fitted classifier or
        // an independent acoustic corpus.
        const long sweepTotal = 12L * Rate;
        int cases = 0, baselineCount = 0, centeredCount = 0, recovered = 0, improved = 0;
        int[] windows = [2 * Rate, 5 * Rate / 2, 4 * Rate, 6 * Rate];
        foreach (int period in new[] { 15000, 18000, 24000, 30000, 40000 })
        foreach (int outPhase in new[] { 0, 6000 })
        {
            var a = StudyTrack("sweep-out", MixTestRhythm(sweepTotal, outPhase, period), sweepTotal);
            foreach (int drift in new[] { -1000, -600, -300, 0, 300, 600, 1000 })
            foreach (int inPhase in new[] { 0, 4000, 12000 })
            {
                var b = StudyTrack("sweep-in", MixTestRhythm(sweepTotal, inPhase, period + drift), sweepTotal);
                foreach (int maximum in windows)
                {
                    cases++;
                    var baseline = Baseline(a, b, maximum, out var baselineReason);
                    var candidate = Centered(a, b, maximum, out var centeredReason);
                    Require((baseline is not null) == (baselineReason == IntelligentAutoMixStartReason.Aligned) &&
                        (candidate is not null) == (centeredReason == IntelligentAutoMixStartReason.Aligned),
                        "Planner experiment returned a reason inconsistent with its decision.");
                    if (baseline is not null)
                    {
                        baselineCount++;
                        Require(candidate is not null && candidate.SelectionScore + 1e-12 >= baseline.SelectionScore,
                            "The additive ablation lost or worsened the original admissible decision.");
                        if (candidate!.SelectionScore > baseline.SelectionScore + 1e-12) improved++;
                    }
                    if (candidate is not null)
                    {
                        centeredCount++;
                        if (baseline is null) recovered++;
                        CheckGeometry(a, b, candidate, maximum);
                    }
                }
            }
        }
        Require(cases == 840 && recovered > 0 && improved > 0 &&
            centeredCount - baselineCount == recovered && centeredCount < cases,
            "The frozen synthetic sweep did not exercise both recovery and rejection.");
        Console.WriteLine($"R16 synthetic phase ablation: cases={cases}, anchored={baselineCount}, " +
            $"centered={centeredCount}, recovered={recovered}, commonScoreImproved={improved}, lost=0.");
    }

    private static CachedTrack StudyTrack(string name, TrackBeatGrid? grid, long total) =>
        new(name, Path.Combine(Path.GetTempPath(), name + ".study-unused.pcm"),
            new TrackWaveform([], total, 1920) { Rhythm = grid });

    private static IntelligentAutoMixPlan? Baseline(CachedTrack a, CachedTrack b, int maximum,
        out IntelligentAutoMixStartReason reason) =>
        IntelligentAutoMixPlanner.Plan(a, b, a.EffectiveRhythm, b.EffectiveRhythm, maximum, out reason);

    private static IntelligentAutoMixPlan? Centered(CachedTrack a, CachedTrack b, int maximum,
        out IntelligentAutoMixStartReason reason) =>
        IntelligentAutoMixPlanner.PlanCenteredForResearch(a, b, a.EffectiveRhythm, b.EffectiveRhythm, maximum, out reason);

    // Independent coordinate check: compare the emitted metrics to beat
    // positions actually inside the overlap, not to the fitting calculation.
    private static void CheckGeometry(CachedTrack a, CachedTrack b, IntelligentAutoMixPlan plan, int maximum)
    {
        long end = a.Waveform.TotalFrames, start = end - plan.FadeFrames, nominal = end - maximum;
        var outgoing = a.EffectiveRhythm!.BeatFrames;
        var incoming = b.EffectiveRhythm!.BeatFrames;
        double period = Rate * 60d / plan.IncomingBpm;
        double tolerance = Math.Min(Rate * 35 / 1000, period * .10);
        Require(plan.IsCurrent(a, b) && plan.FadeFrames >= Rate && plan.FadeFrames <= maximum &&
            start >= nominal && start <= nominal + Math.Min(Rate, maximum / 3) &&
            plan.MatchedBeats is >= 4 and <= 64 && Math.Abs(plan.OutgoingBpm / plan.IncomingBpm - 1) <= .035,
            "Experimental plan changed the source snapshots, bounded geometry or tempo gate.");
        int anchor = Array.FindIndex(outgoing, frame => frame >= start &&
            Math.Abs(frame - (start + incoming[0])) <= tolerance);
        int incomingCount = incoming.Count(frame => frame < plan.FadeFrames);
        Require(anchor >= 0 && anchor + plan.MatchedBeats <= outgoing.Length &&
            plan.MatchedBeats == Math.Min(incomingCount, outgoing.Length - anchor) &&
            Math.Abs(incomingCount - (outgoing.Length - anchor)) <= 1 &&
            outgoing.Take(anchor).Count(frame => frame >= start) <= 1 &&
            incoming[plan.MatchedBeats - 1] < plan.FadeFrames,
            "Experimental plan invented a paired beat outside the actual overlap.");
        long maximumError = 0, sum = 0;
        for (int i = 0; i < plan.MatchedBeats; i++)
        {
            long error = Math.Abs(outgoing[anchor + i] - (start + incoming[i]));
            sum += error;
            maximumError = Math.Max(maximumError, error);
        }
        double mean = sum / (double)plan.MatchedBeats;
        Require(maximumError == plan.MaximumPhaseErrorFrames && Math.Abs(mean - plan.MeanPhaseErrorFrames) < 1e-9 &&
            maximumError <= tolerance && mean <= tolerance * .55 &&
            end - outgoing[anchor + plan.MatchedBeats - 1] <= period * 1.25 &&
            plan.FadeFrames - incoming[plan.MatchedBeats - 1] <= period * 1.25,
            "Experimental phase metrics or boundary evidence does not match the paired coordinates.");
    }
}
