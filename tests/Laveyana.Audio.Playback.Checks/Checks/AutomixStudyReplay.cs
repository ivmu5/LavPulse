using System.Text.Json;
using Laveyana.Audio.Playback;

/// <summary>Offline ablation of production planning and the research-only centered fit.
/// No playback, source decoding, profile inference or duplicated planner.</summary>
internal static class AutomixStudyReplay
{
    private static readonly int[] WindowsMilliseconds = [2500, 4000, 6000, 8000, 12000];

    internal sealed record PlannerSummary(int AcceptedPairs, SortedDictionary<string, int> Rejections,
        double? MeanOfPlanMeanPhaseErrorMs, double? MaximumPlanPhaseErrorMs,
        double? MeanPlannedFadeMs, double? MeanMatchedBeats);

    internal sealed record CommonSummary(int Pairs, double? BaselineMeanOfPlanMeanPhaseErrorMs,
        double? CenteredMeanOfPlanMeanPhaseErrorMs, double? CenteredMinusBaselineMeanPhaseErrorMs,
        int CenteredLowerMeanErrorPairs, int CenteredEqualMeanErrorPairs, int CenteredHigherMeanErrorPairs);

    internal sealed record WindowSummary(int WindowMilliseconds, int OrderedPairs, PlannerSummary Baseline,
        PlannerSummary Centered, int RescuedPairs, int LostPairs, int NeitherAcceptedPairs, CommonSummary Common);

    internal sealed record StudySummary(string Scope, int Tracks, int ConfirmedGridTracks,
        int TracksWithMixEvidence, int OrderedPairs, WindowSummary[] Windows);

    internal static int Run(string archivePath)
    {
        CachedTrack[] tracks;
        try
        {
            tracks = AutomixStudyArchive.Read(archivePath);
        }
        catch (AutomixStudyInputException ex)
        {
            Console.Error.WriteLine("Automix study input rejected: " + ex.Message);
            return 2;
        }
        Console.WriteLine(Serialize(Analyze(tracks)));
        return 0;
    }

    internal static string Serialize(StudySummary result) => JsonSerializer.Serialize(result,
        new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    internal static StudySummary Analyze(CachedTrack[] tracks)
    {
        if (tracks.Length is < 1 or > AutomixStudyArchive.MaximumTracks)
            throw new ArgumentOutOfRangeException(nameof(tracks));
        int pairs = tracks.Length * (tracks.Length - 1);
        var windows = new WindowSummary[WindowsMilliseconds.Length];
        for (int w = 0; w < windows.Length; w++)
        {
            int milliseconds = WindowsMilliseconds[w];
            int frames = milliseconds * PlaybackFormat.SampleRate / 1000;
            var baseline = new PlannerAccumulator();
            var centered = new PlannerAccumulator();
            int rescued = 0, lost = 0, neither = 0, common = 0;
            int lower = 0, equal = 0, higher = 0;
            double commonBaseline = 0, commonCentered = 0;
            for (int i = 0; i < tracks.Length; i++)
            for (int j = 0; j < tracks.Length; j++)
            {
                if (i == j) continue;
                CachedTrack a = tracks[i], b = tracks[j];
                var ag = a.EffectiveRhythm;
                var bg = b.EffectiveRhythm;
                var original = IntelligentAutoMixPlanner.Plan(a, b, ag, bg, frames, out var originalReason);
                var experiment = IntelligentAutoMixPlanner.PlanCenteredForResearch(a, b, ag, bg, frames, out var experimentalReason);
                baseline.Observe(original, originalReason);
                centered.Observe(experiment, experimentalReason);
                if (original is null && experiment is null) neither++;
                else if (original is null) rescued++;
                else if (experiment is null) lost++;
                else
                {
                    common++;
                    commonBaseline += original.MeanPhaseErrorFrames;
                    commonCentered += experiment.MeanPhaseErrorFrames;
                    double delta = experiment.MeanPhaseErrorFrames - original.MeanPhaseErrorFrames;
                    if (Math.Abs(delta) <= 1e-9) equal++;
                    else if (delta < 0) lower++;
                    else higher++;
                }
            }
            windows[w] = new WindowSummary(milliseconds, pairs, baseline.Summarize(), centered.Summarize(),
                rescued, lost, neither, new CommonSummary(common,
                    MeanMilliseconds(commonBaseline, common), MeanMilliseconds(commonCentered, common),
                    MeanMilliseconds(commonCentered - commonBaseline, common), lower, equal, higher));
        }
        return new StudySummary(
            "Confirmed machine beat and tempo-section CSV projection only, not a reconstruction of the full analysis. " +
            "Manual acceptance, predictions, onset evidence, harmony, energy, meter, loudness, PCM, successor readiness, " +
            "render decisions and listening labels are absent. Distinct ordered pair counts are not independent samples. " +
            "Accepted means a candidate plan on this projection, not an actual or perceptually successful transition.",
            tracks.Length, tracks.Count(t => t.EffectiveRhythm?.HasBeatGrid == true),
            tracks.Count(t => t.HasMixRhythm), pairs, windows);
    }

    private static double? MeanMilliseconds(double totalFrames, int count) =>
        count > 0 ? totalFrames * 1000 / PlaybackFormat.SampleRate / count : null;

    private sealed class PlannerAccumulator
    {
        private readonly SortedDictionary<string, int> _rejections = new(StringComparer.Ordinal);
        private int _accepted;
        private long _maxPhaseError;
        private double _phaseError, _fade, _beats;

        internal void Observe(IntelligentAutoMixPlan? plan, IntelligentAutoMixStartReason reason)
        {
            if ((plan is not null) != (reason == IntelligentAutoMixStartReason.Aligned))
                throw new InvalidOperationException("Planner returned inconsistent aligned/rejection evidence.");
            if (plan is null)
            {
                string key = reason.ToString();
                _rejections[key] = _rejections.GetValueOrDefault(key) + 1;
                return;
            }
            _accepted++;
            _phaseError += plan.MeanPhaseErrorFrames;
            _maxPhaseError = Math.Max(_maxPhaseError, plan.MaximumPhaseErrorFrames);
            _fade += plan.FadeFrames;
            _beats += plan.MatchedBeats;
        }

        internal PlannerSummary Summarize() => new(_accepted, _rejections,
            MeanMilliseconds(_phaseError, _accepted),
            _accepted > 0 ? _maxPhaseError * 1000d / PlaybackFormat.SampleRate : null,
            MeanMilliseconds(_fade, _accepted), _accepted > 0 ? _beats / _accepted : null);
    }
}
