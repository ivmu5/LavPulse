using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Analysis.Diagnostics;

namespace Laveyana.LavPulse.Tracks;

/// <summary>Lossless numeric export of an opt-in analysis trace. Invariant culture,
/// exact PCM frame positions, no sampling beyond the analyzer's own limits.</summary>
internal static class TrackDiagnosticCsv
{
    internal const string AuditColumns = "frame,band_30_100,band_100_220,band_220_600,band_600_2000,band_2000_7900";

    internal static async Task WriteAsync(ZipArchive zip, string prefix, TrackIssueReport report,
        TrackDiagnosticSnapshot snapshot, CancellationToken token, bool compact = false)
    {
        var waveform = snapshot.Waveform;
        var trace = snapshot.Trace;
        var grid = waveform.Rhythm;
        string version = typeof(TrackPreparation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        await Write(zip, prefix + "metadata.txt", (string[])[
            "Trace schema: " + TrackRhythmTrace.SchemaVersion,
            "Origin: fresh analysis at export, not the saved report analysis.txt",
            "Decoder: " + trace.Decoder,
            "Playback assembly informational version: " + version,
            $"Joint configuration: beam={RhythmJointDecoder.BeamWidth}; stride_hops={RhythmJointDecoder.Stride}; phase_bins={RhythmJointDecoder.PhaseCount}; min_bpm={RhythmJointDecoder.MinBpm}; max_bpm={RhythmJointDecoder.MaxBpm}",
            string.Create(CultureInfo.InvariantCulture, $"Sample rate: {PlaybackFormat.SampleRate}; total PCM frames: {waveform.TotalFrames}; envelope hop frames: {trace.HopFrames}"),
            "Track SHA-256 library ID: " + report.Id,
            $"Audit feature version: {RhythmAuditFlux.Version}; joint decoder version: {RhythmJointDecoder.Version}; hop frames: {RhythmAuditFlux.HopFrames}; truncated: {trace.AuditTruncated}",
            string.Create(CultureInfo.InvariantCulture, $"Audit features ms: {trace.AuditFeatureMs:R}; audit path ms: {trace.AuditDecodeMs:R}"),
            $"Metric phase lanes: {trace.AuditResult.MetricPaths.Length}; budget reached: {trace.AuditResult.MetricBudgetReached}",
            $"Role classifier: {RhythmEventClassifier.Version}; selector: {RhythmMetricSelector.Version}; block frames: {RhythmMetricSelector.BlockFrames}",
            $"Refined metric lanes: {trace.AuditResult.RefinedMetricPaths.Length}; budget reached: {trace.AuditResult.RefinedMetricBudgetReached}",
            $"Envelope phase version: {RhythmJointDecoder.EnvelopePhaseVersion}; paths: {trace.AuditResult.EnvelopePaths.Length}",
            $"Phase agreement version: {RhythmPhaseAgreement.Version}; block frames: {RhythmPhaseAgreement.BlockFrames}",
            $"Template version: {RhythmTemplateAnalyzer.Version}; clusters: {RhythmTemplateAnalyzer.Clusters}; slots: {RhythmTemplateAnalyzer.Slots}; reference: {trace.Templates.Reference}; rank: {trace.Templates.Ranked}; guarded: {trace.Templates.Guarded}",
            $"Conditional template rank: {trace.Templates.ConditionalRanked}; guarded: {trace.Templates.ConditionalGuarded}",
            $"Soft template rank: {trace.Templates.SoftRanked}; guarded: {trace.Templates.SoftGuarded}",
            TrackAnalysisReport.Create(report.FileName, waveform, snapshot.Info, report.Title, report.Artist)
        ], token).ConfigureAwait(false);

        await WriteRhythmSummaryAsync(zip, prefix, report.Id, version, waveform, token).ConfigureAwait(false);
        await Write(zip, prefix + "analysis-timings.csv", Rows("stage,wall_ms",
            trace.StageTimings.Select(t=>string.Create(CultureInfo.InvariantCulture, $"{t.Stage},{t.Milliseconds:R}"))), token).ConfigureAwait(false);
        await Write(zip, prefix + "energy.csv",
            Rows("frame,low,mid,high", trace.Energy.Select((e, i) =>
                string.Create(CultureInfo.InvariantCulture, $"{(long)i * trace.HopFrames},{e.Low:R},{e.Mid:R},{e.High:R}"))), token).ConfigureAwait(false);
        await Write(zip, prefix + "spectral-flux.csv",
            Rows("frame,sub_20_60,bass_60_150,low_mid_150_400,mid_400_2000,high_2000_16000",
                trace.SpectralFlux.Select(f => string.Create(CultureInfo.InvariantCulture,
                    $"{f.Frame},{f.Sub:R},{f.Bass:R},{f.LowMid:R},{f.Mid:R},{f.High:R}"))), token).ConfigureAwait(false);
        if (compact && CanEncodeAudit(trace.AuditFlux, token))
        {
            string manifest = "{\"version\":1,\"tables\":{\"audit-flux\":{\"path\":\"audit-flux.lptr\",\"encoding\":\"lptr-v2\",\"featureVersion\":" +
                RhythmAuditFlux.Version.ToString(CultureInfo.InvariantCulture) + ",\"hopFrames\":" +
                RhythmAuditFlux.HopFrames.ToString(CultureInfo.InvariantCulture) + "}}}";
            await Write(zip, prefix + "tables.json", new[] { manifest }, token).ConfigureAwait(false);
            var entry = zip.CreateEntry(prefix + "audit-flux.lptr", CompressionLevel.NoCompression);
            using var binary = entry.Open();
            BlockTrace.WriteRegularFloat32(binary, AuditColumns.Split(','), trace.AuditFlux.Count, trace.AuditFlux[0].Frame,
                RhythmAuditFlux.HopFrames, (row, band) => trace.AuditFlux[row].Band(band), token);
        }
        else
        {
            await Write(zip, prefix + "audit-flux.csv", Rows(AuditColumns,
                trace.AuditFlux.Select(f => string.Create(CultureInfo.InvariantCulture,
                    $"{f.Frame},{f.Sub:R},{f.Bass:R},{f.LowMid:R},{f.Mid:R},{f.High:R}"))), token).ConfigureAwait(false);
        }
        foreach (var (name,path) in new[] { ("audit-baseline",trace.AuditResult.Baseline),
            ("joint",trace.AuditResult.Joint), ("joint-alternative",trace.AuditResult.Alternative),
            ("hybrid-tempogram", trace.AuditResult.HybridTempogram) }
            .Concat(trace.AuditResult.EnvelopePaths.Select(p=>(p.Name,p.Path))))
        {
            await Write(zip,prefix+name+"-states.csv",Rows("frame,bpm,phase_cycles,tempo_evidence,phase_evidence,prefix_margin,inactive,inactive_boundary_frame",
                path.States.Select(s=>string.Create(CultureInfo.InvariantCulture,
                    $"{s.Frame},{s.Bpm:R},{s.PhaseCycles:R},{s.TempoEvidence:R},{s.PhaseEvidence:R},{s.Margin:R},{(s.Inactive?1:0)},{s.InactiveBoundaryFrame}"))),token).ConfigureAwait(false);
            await Write(zip,prefix+name+"-beats.csv",Rows("frame,index,observed,low_evidence,high_evidence,activity_region",
                path.Beats.Select(b=>string.Create(CultureInfo.InvariantCulture, $"{b.Frame},{b.Index},{(b.Observed?1:0)},{b.LowEvidence:R},{b.HighEvidence:R},{b.ActivityRegion}"))),token).ConfigureAwait(false);
        }
        foreach(var (filePrefix,metricPaths) in new[] { ("metric",trace.AuditResult.MetricPaths),
            ("refined-metric",trace.AuditResult.RefinedMetricPaths) })
        {
            await Write(zip,prefix+filePrefix+"-paths.csv",Rows(
                "id,numerator,denominator,lane,lane_count,mean_tempo_evidence,mean_phase_evidence,beat_count",
                metricPaths.Select((p,i)=>string.Create(CultureInfo.InvariantCulture,
                    $"{i},{p.Numerator},{p.Denominator},{p.Lane},{p.LaneCount},{p.MeanTempoEvidence:R},{p.MeanPhaseEvidence:R},{p.Path.Beats.Length}"))),token).ConfigureAwait(false);
            await Write(zip,prefix+filePrefix+"-states.csv",Rows(
                "id,frame,bpm,phase_cycles,tempo_evidence,phase_evidence,inactive,inactive_boundary_frame",
                metricPaths.SelectMany((p,i)=>p.Path.States.Select(s=>string.Create(CultureInfo.InvariantCulture,
                    $"{i},{s.Frame},{s.Bpm:R},{s.PhaseCycles:R},{s.TempoEvidence:R},{s.PhaseEvidence:R},{(s.Inactive?1:0)},{s.InactiveBoundaryFrame}")))),token).ConfigureAwait(false);
            await Write(zip,prefix+filePrefix+"-beats.csv",Rows(
                "id,frame,index,observed,low_evidence,high_evidence,activity_region",
                metricPaths.SelectMany((p,i)=>p.Path.Beats.Select(b=>string.Create(CultureInfo.InvariantCulture,
                    $"{i},{b.Frame},{b.Index},{(b.Observed?1:0)},{b.LowEvidence:R},{b.HighEvidence:R},{b.ActivityRegion}")))),token).ConfigureAwait(false);
        }
        var role=trace.AuditResult.RoleSelection;
        await Write(zip,prefix+"rhythm-events.csv",Rows(
            "frame,strength,sharpness,tail_ratio,low,middle,high,kick_proxy,snare_proxy,hat_proxy,bass_tail_proxy",
            role.Events.Select(e=>string.Create(CultureInfo.InvariantCulture,
                $"{e.Frame},{e.Strength:R},{e.Sharpness:R},{e.TailRatio:R},{e.Low:R},{e.Middle:R},{e.High:R},{e.Kick:R},{e.Snare:R},{e.Hat:R},{e.BassTail:R}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"role-candidates.csv",Rows(
            "start_frame,end_frame_exclusive,path_id,score,attack_recall,beat_support,hat_alignment,alternation,contrast,period_frames,beat_count,event_count,local_support,eligible",
            role.Candidates.Select(q=>string.Create(CultureInfo.InvariantCulture,
                $"{q.StartFrame},{q.EndFrame},{q.PathId},{q.Evidence.Score:R},{q.Evidence.AttackRecall:R},{q.Evidence.BeatSupport:R},{q.Evidence.HatAlignment:R},{q.Evidence.Alternation:R},{q.Evidence.Contrast:R},{q.Evidence.PeriodFrames:R},{q.Evidence.BeatCount},{q.Evidence.EventCount},{(q.LocallySupported?1:0)},{(q.Eligible?1:0)}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"role-decisions.csv",Rows(
            "start_frame,end_frame_exclusive,selected_path_id,local_best_path_id,baseline_score,best_score,runner_up_gap,ambiguous,reason",
            role.Decisions.Select(d=>string.Create(CultureInfo.InvariantCulture,
                $"{d.StartFrame},{d.EndFrame},{d.SelectedPathId},{d.LocalBestPathId},{d.BaselineScore:R},{d.BestScore:R},{d.RunnerUpGap:R},{(d.Ambiguous?1:0)},{d.Reason}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"role-selected-beats.csv",Rows("frame,source_index,path_id,observed,activity_region",
            role.Beats.Select(b=>string.Create(CultureInfo.InvariantCulture,
                $"{b.Beat.Frame},{b.Beat.Index},{b.PathId},{(b.Beat.Observed?1:0)},{b.Beat.ActivityRegion}"))),token).ConfigureAwait(false);
        var agreement = RhythmPhaseAgreement.Analyze(trace.AuditResult, grid?.BeatFrames ?? [], waveform.TotalFrames, token);
        await Write(zip,prefix+"phase-agreement.csv",Rows(
            "start_frame,end_frame_exclusive,left,right,left_count,right_count,left_period_frames,right_period_frames,matches_70ms,offset_cycles,concentration,status",
            agreement.Select(r=>string.Create(CultureInfo.InvariantCulture,
                $"{r.StartFrame},{r.EndFrame},{r.Left},{r.Right},{r.LeftCount},{r.RightCount},{r.LeftPeriod:R},{r.RightPeriod:R},{r.Matches70},{r.OffsetCycles:R},{r.Concentration:R},{r.Status}"))),token).ConfigureAwait(false);
        var templates=trace.Templates;
        await Write(zip,prefix+"template-prototypes.csv",Rows("test_fold,cluster,low,middle,high,sharpness,training_count",
            templates.Prototypes.Select(p=>string.Create(CultureInfo.InvariantCulture,
                $"{p.TestFold},{p.Cluster},{p.Low:R},{p.Middle:R},{p.High:R},{p.Sharpness:R},{p.TrainingCount}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-evidence.csv",Rows("name,test_fold,training_events,test_events,coverage,phase_gain,two_gain,three_gain,four_gain,conditional_four_gain,soft_four_gain",
            templates.Evidence.Select(e=>string.Create(CultureInfo.InvariantCulture,
                $"{e.Name},{e.TestFold},{e.TrainingEvents},{e.TestEvents},{e.Coverage:R},{e.PhaseGain:R},{e.TwoGain:R},{e.ThreeGain:R},{e.FourGain:R},{e.ConditionalFourGain:R},{e.SoftFourGain:R}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-accents.csv",Rows("name,test_fold,cluster,beat_position,phase_slot,training_events",
            templates.Accents.Select(r=>string.Create(CultureInfo.InvariantCulture,
                $"{r.Name},{r.TestFold},{r.Cluster},{r.BeatPosition},{r.PhaseSlot},{r.TrainingEvents}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-ranked-beats.csv",Rows("frame",templates.RankedBeats.Select(Frame)),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-guarded-beats.csv",Rows("frame",templates.GuardedBeats.Select(Frame)),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-conditional-ranked-beats.csv",Rows("frame",templates.ConditionalRankedBeats.Select(Frame)),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-conditional-guarded-beats.csv",Rows("frame",templates.ConditionalGuardedBeats.Select(Frame)),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-soft-folds.csv",Rows(
            "test_fold,temperature,mean_training_entropy,mean_test_entropy,training_events,test_events",
            templates.SoftFolds.Select(f=>string.Create(CultureInfo.InvariantCulture,
                $"{f.TestFold},{f.Temperature:R},{f.MeanTrainingEntropy:R},{f.MeanTestEntropy:R},{f.TrainingEvents},{f.TestEvents}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-soft-ranked-beats.csv",Rows("frame",templates.SoftRankedBeats.Select(Frame)),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-soft-guarded-beats.csv",Rows("frame",templates.SoftGuardedBeats.Select(Frame)),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-transition-evidence.csv",Rows(
            "name,test_fold,test_events,training_pairs,test_pairs,gain,increment",
            templates.TransitionEvidence.Select(e=>string.Create(CultureInfo.InvariantCulture,
                $"{e.Name},{e.TestFold},{e.TestEvents},{e.TrainingPairs},{e.TestPairs},{e.Gain:R},{e.Increment:R}"))),token).ConfigureAwait(false);
        await Write(zip,prefix+"template-soft-block-comparison.csv",Rows(
            "candidate,reference,start_frame,common_events,candidate_gain,reference_gain,difference",
            templates.SoftBlockComparisons.Select(e=>string.Create(CultureInfo.InvariantCulture,
                $"{e.Candidate},{e.Reference},{e.StartFrame},{e.CommonEvents},{e.CandidateGain:R},{e.ReferenceGain:R},{e.Difference:R}"))),token).ConfigureAwait(false);
        await Write(zip, prefix + "onsets.csv",
            Rows("frame,strength,accent", trace.Onsets.Select(o =>
                string.Create(CultureInfo.InvariantCulture, $"{o.Frame},{o.Strength:R},{o.Accent:R}"))), token).ConfigureAwait(false);
        await Write(zip, prefix + "waveform.csv",
            Rows("frame,peak,low,mid,high", waveform.Points.Select((p, i) =>
                string.Create(CultureInfo.InvariantCulture, $"{(long)i * waveform.FramesPerPoint},{p.Peak:R},{p.Low:R},{p.Mid:R},{p.High:R}"))), token).ConfigureAwait(false);
        if (waveform.MusicProfile is { } profile)
        {
            await Write(zip, prefix + "music-energy.csv", Rows("start_frame,end_frame_exclusive,relative_energy,bass_share,attacks_per_second",
                profile.Energy.Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.StartFrame},{e.EndFrame},{e.Energy:R},{e.BassShare:R},{e.AttacksPerSecond:R}"))), token).ConfigureAwait(false);
            await Write(zip, prefix + "music-structure.csv", Rows("start_frame,end_frame_exclusive,kind,relative_energy",
                profile.Structure.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.StartFrame},{s.EndFrame},{s.Kind},{s.Energy:R}"))), token).ConfigureAwait(false);
            await Write(zip, prefix + "local-keys.csv", Rows("start_frame,end_frame_exclusive,tonic,mode,confidence,correlation,margin",
                profile.LocalKeys.Select(k => k.Key is { } key ?
                    string.Create(CultureInfo.InvariantCulture, $"{k.StartFrame},{k.EndFrame},{key.Tonic},{key.Mode},{key.Confidence:R},{key.Correlation:R},{key.Margin:R}") :
                    string.Create(CultureInfo.InvariantCulture, $"{k.StartFrame},{k.EndFrame},,,,,"))), token).ConfigureAwait(false);
            await Write(zip, prefix + "downbeats.csv", Rows("frame,pulses_per_bar,confidence",
                profile.Meter.SelectMany(m => m.Downbeats.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f},{m.PulsesPerBar},{m.Confidence:R}")))), token).ConfigureAwait(false);
            if (profile.Loudness is { } loudness)
                await Write(zip, prefix + "loudness.csv", Rows("end_frame,short_term_lufs",
                    loudness.ShortTerm.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.EndFrame},{s.Lufs:R}"))), token).ConfigureAwait(false);
        }
        if (grid is not null)
        {
            await Write(zip, prefix + "rhythm-hypotheses.csv", Rows(
                "id,start_frame,end_frame_exclusive,bpm,reference_bpm,tempo_confidence,phase_confidence,stability,coverage,score,preferred,local_preferred,recovery_candidate,attack_coverage,reference_agreement,phase_offset,relative_pulse,family_preferred,family_only,reference_candidate,family_score,harmonic_support,bass_attack_recall,bass_beat_precision,percussion_attack_recall,percussion_beat_precision",
                grid.RhythmHypotheses.Select((h,i) => string.Create(CultureInfo.InvariantCulture,
                    $"{i},{h.StartFrame},{h.EndFrame},{h.Bpm:R},{h.ReferenceBpm:R},{h.TempoConfidence:R},{h.PhaseConfidence:R},{h.Stability:R},{h.Coverage:R},{h.Score:R},{(h.IsPreferred ? 1 : 0)},{(h.IsLocalPreferred ? 1 : 0)},{(h.IsRecoveryCandidate ? 1 : 0)},{h.AttackCoverage:R},{h.ReferenceAgreement:R},{h.PhaseOffset:R},{h.RelativePulse},{(h.IsFamilyPreferred ? 1 : 0)},{(h.IsFamilyOnly ? 1 : 0)},{(h.IsReferenceCandidate ? 1 : 0)},{h.FamilyScore:R},{h.HarmonicSupport:R},{h.BassAttackRecall:R},{h.BassBeatPrecision:R},{h.PercussionAttackRecall:R},{h.PercussionBeatPrecision:R}"))), token).ConfigureAwait(false);
            await Write(zip, prefix + "hypothesis-beats.csv", Rows("id,frame",
                grid.RhythmHypotheses.SelectMany((h,i) => h.CandidateFrames.Select(f =>
                    string.Create(CultureInfo.InvariantCulture, $"{i},{f}")))), token).ConfigureAwait(false);
            await Write(zip, prefix + "beats.csv", Rows("frame",
                grid.BeatFrames.Select(Frame)), token).ConfigureAwait(false);
            await Write(zip, prefix + "predicted-beats.csv", Rows("frame",
                grid.PredictedBeatFrames.Select(Frame)), token).ConfigureAwait(false);
            await Write(zip, prefix + "beat-evidence.csv", Rows(
                "frame,confidence,correction_frames,matched_onset,energy_break,confirmed",
                grid.BeatEstimates.Select(e => string.Create(CultureInfo.InvariantCulture,
                    $"{e.Frame},{e.Confidence:R},{e.CorrectionFrames},{(e.MatchedOnset ? 1 : 0)},{(e.EnergyBreak ? 1 : 0)},{(e.Confirmed ? 1 : 0)}"))), token).ConfigureAwait(false);
            await Write(zip, prefix + "transients.csv", Rows("frame",
                grid.TransientFrames.Select(Frame)), token).ConfigureAwait(false);
            await Write(zip, prefix + "sections.csv",
                Rows("start_frame,end_frame_exclusive,bpm,confidence,onsets,matched_beats", grid.Sections.Select(s =>
                    string.Create(CultureInfo.InvariantCulture, $"{s.StartFrame},{s.EndFrame},{s.Bpm:R},{s.Confidence:R},{s.OnsetCount},{s.MatchedBeats}"))), token).ConfigureAwait(false);
            await Write(zip, prefix + "windows.csv",
                Rows("window,start_frame,end_frame,bpm,confidence,onsets,accepted", grid.Windows.Select((w, i) =>
                    string.Create(CultureInfo.InvariantCulture, $"{i},{w.StartFrame},{w.EndFrame},{w.Bpm:R},{w.Confidence:R},{w.OnsetCount},{(w.Accepted ? 1 : 0)}"))), token).ConfigureAwait(false);
        }
        if (trace.TempoScores is { } scores)
        {
            await Write(zip, prefix + "tempo-scores.csv", TempoRows(trace, scores), token).ConfigureAwait(false);
        }
        if (trace.RawTempoScores is { } rawScores)
            await Write(zip, prefix + "raw-tempo-scores.csv", TempoRows(trace, rawScores), token).ConfigureAwait(false);
        if (trace.PhaseScores is { } phaseScores)
            await Write(zip, prefix + "phase-scores.csv", TempoRows(trace, phaseScores), token).ConfigureAwait(false);
        if (trace.ConfidenceScores is { } confidenceScores)
            await Write(zip, prefix + "confidence-scores.csv", TempoRows(trace, confidenceScores), token).ConfigureAwait(false);
        if (trace.PeriodicityScores is { } periodicity)
            await Write(zip, prefix + "periodicity-scores.csv", TempoRows(trace, periodicity), token).ConfigureAwait(false);
        await Write(zip, prefix + "section-attempts.csv", Rows(
            "first_window,end_window_exclusive,recovery,mean_confidence,bpm,anchor_bpm,phase_hops,start_frame,end_frame_exclusive,beats,matched,strong_onsets,decision",
            trace.Attempts.Select(a => string.Create(CultureInfo.InvariantCulture,
                $"{a.FirstWindow},{a.EndWindowExclusive},{(a.Recovery ? 1 : 0)},{a.MeanConfidence:R},{a.Bpm:R},{a.AnchorBpm:R},{a.PhaseInHops:R},{a.StartFrame},{a.EndFrame},{a.BeatCount},{a.MatchedBeats},{(a.UsesStrongOnsets ? 1 : 0)},{a.Decision}"))), token).ConfigureAwait(false);

        await Write(zip, prefix + "phase-hypotheses.csv", Rows(
            "first_window,end_window_exclusive,bpm,original_phase_hops,selected_phase_hops,original_score,best_score,subdivision,alternate",
            trace.PhaseAttempts.Select(a => string.Create(CultureInfo.InvariantCulture,
                $"{a.FirstWindow},{a.EndWindowExclusive},{a.Bpm:R},{a.OriginalPhase:R},{a.SelectedPhase:R},{a.OriginalScore:R},{a.SelectedScore:R},{(a.Subdivision ? 1 : 0)},{(a.Alternate ? 1 : 0)}"))), token).ConfigureAwait(false);
        await Write(zip, prefix + "bridge-attempts.csv", Rows(
            "start_frame,end_frame,bpm,phase_error_beats,periodicity,predictions,supported,accepted,decision",
            trace.BridgeAttempts.Select(a => string.Create(CultureInfo.InvariantCulture,
                $"{a.StartFrame},{a.EndFrame},{a.Bpm:R},{a.PhaseErrorBeats:R},{a.Periodicity:R},{a.Predictions},{a.Supported},{(a.Accepted ? 1 : 0)},{a.Decision}"))), token).ConfigureAwait(false);

        await Write(zip, prefix + "section-phase-path.csv", Rows(
            "start_frame,end_frame,bpm,candidates,original_score,selected_score,shift_beats",
            trace.SectionPhasePath.OrderBy(a => a.StartFrame).Select(a => string.Create(CultureInfo.InvariantCulture,
                $"{a.StartFrame},{a.EndFrame},{a.Bpm:R},{a.Candidates},{a.OriginalScore:R},{a.SelectedScore:R},{a.ShiftBeats:R}"))), token).ConfigureAwait(false);
        if (grid is not null)
            await Write(zip, prefix + "metrical-pulses.csv", Rows(
                "window,beat_bpm,subdivision_factor,subdivision_bpm,accepted",
                grid.Windows.Select((w, i) => string.Create(CultureInfo.InvariantCulture,
                    $"{i},{w.Bpm:R},{w.SubdivisionFactor},{w.SubdivisionBpm:R},{(w.Accepted ? 1 : 0)}"))), token).ConfigureAwait(false);
        await Write(zip, prefix + "metric-root.csv", Rows("bpm,triple,strength",
            trace.MetricRoot is { } root
                ? new[] { string.Create(CultureInfo.InvariantCulture, $"{root.Bpm:R},{(root.Triple ? 1 : 0)},{root.Strength:R}") }
                : Array.Empty<string>()), token).ConfigureAwait(false);

        // The tap timestamp, uncertainty, original displayed grid context and
        // optional version remain in annotations.json. Compare the raw frame
        // to the newly analyzed grid without modifying the tap itself.
        await Write(zip, prefix + "tap-comparison.csv", Rows(
            "tap_frame,tolerance_ms,visual_delay_ms,observed_nearest_beat_frame,observed_nearest_transient_frame,observed_bpm,fresh_nearest_beat_frame,fresh_offset_ms,fresh_bpm",
            (report.BeatTaps ?? []).Select(tap =>
            {
                long? nearest = Nearest(grid?.BeatFrames, tap.Frame);
                double? delta = nearest is long b ? (tap.Frame - b) * 1000d / PlaybackFormat.SampleRate : null;
                return string.Join(",", Frame(tap.Frame), tap.TimingToleranceMilliseconds.ToString(CultureInfo.InvariantCulture),
                    tap.VisualDelayMilliseconds.ToString(CultureInfo.InvariantCulture), NullableFrame(tap.NearestBeatFrame),
                    NullableFrame(tap.NearestTransientFrame), Number(tap.LocalBpm), NullableFrame(nearest),
                    Number(delta), Number(grid?.BpmAt(tap.Frame)));
            })), token).ConfigureAwait(false);
    }

    private static bool CanEncodeAudit(IReadOnlyList<RhythmSpectrumFrame> rows, CancellationToken token)
    {
        if (rows.Count < 512 || rows.Count > RhythmAuditFlux.MaxFrames || rows[0].Frame < 0) return false;
        long first = rows[0].Frame;
        if (first > long.MaxValue - (rows.Count - 1L) * RhythmAuditFlux.HopFrames) return false;
        for (int row = 0; row < rows.Count; row++)
        {
            if ((row & 255) == 0) token.ThrowIfCancellationRequested();
            var frame = rows[row];
            if (frame.Frame != first + row * (long)RhythmAuditFlux.HopFrames) return false;
            for (int band = 0; band < 5; band++)
                if (!float.IsFinite(frame.Band(band)) || frame.Band(band) < 0) return false;
        }
        return true;
    }

    private static IEnumerable<string> TempoRows(TrackRhythmTrace trace, float[,] scores)
    {
        int columns = scores.GetLength(1);
        yield return "window," + string.Join(",", Enumerable.Range(0, columns)
            .Select(i => (trace.MinimumBpm + i * trace.BpmResolution).ToString("R", CultureInfo.InvariantCulture)));
        var row = new StringBuilder();
        for (int i = 0; i < scores.GetLength(0); i++)
        {
            row.Clear();
            row.Append(CultureInfo.InvariantCulture, $"{i}");
            for (int j = 0; j < columns; j++)
                row.Append(CultureInfo.InvariantCulture, $",{scores[i, j]:R}");
            yield return row.ToString();
        }
    }

    private static IEnumerable<string> Rows(string header, IEnumerable<string> rows)
    {
        yield return header;
        foreach (string row in rows) yield return row;
    }

    private static string Frame(long frame) => frame.ToString(CultureInfo.InvariantCulture);
    private static string NullableFrame(long? frame) => frame is long value ? Frame(value) : "";
    private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "";

    private static long? Nearest(long[]? frames, long frame)
    {
        if (frames is not { Length: > 0 }) return null;
        int i = Array.BinarySearch(frames, frame);
        if (i >= 0) return frames[i];
        i = ~i;
        if (i == 0) return frames[0];
        if (i == frames.Length) return frames[^1];
        return frame - frames[i - 1] <= frames[i] - frame ? frames[i - 1] : frames[i];
    }

    private static async Task WriteRhythmSummaryAsync(ZipArchive zip, string prefix, string id, string version,
        TrackWaveform waveform, CancellationToken token)
    {
        await using var output = zip.CreateEntry(prefix + "rhythm-summary.json", CompressionLevel.Fastest).Open();
        await using var writer = new Utf8JsonWriter(output);
        var grid = waveform.Rhythm;
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("track", id);
        writer.WriteString("analyzerVersion", version);
        writer.WriteNumber("traceSchema", TrackRhythmTrace.SchemaVersion);
        writer.WriteNumber("sampleRateHz", PlaybackFormat.SampleRate);
        writer.WriteNumber("audioFrames", waveform.TotalFrames);
        writer.WriteString("outcome", grid is null || grid.Bpm <= 0 ? "no-estimate" : grid.HasBeatGrid ? "grid" : "low-confidence");
        if (grid is not null && double.IsFinite(grid.Bpm) && grid.Bpm > 0) writer.WriteNumber("bpm", grid.Bpm);
        if (grid is not null && float.IsFinite(grid.Confidence)) writer.WriteNumber("confidence", grid.Confidence);
        writer.WriteNumber("beats", grid?.BeatFrames.Length ?? 0);
        writer.WriteNumber("tempoSections", grid?.Sections.Length ?? 0);
        if (waveform.Timing is { } timing && double.IsFinite(timing.TotalMs)) writer.WriteNumber("analysisMs", timing.TotalMs);
        if (waveform.MusicProfile?.Loudness?.IntegratedLufs is float lufs && float.IsFinite(lufs)) writer.WriteNumber("integratedLufs", lufs);
        writer.WriteEndObject();
        await writer.FlushAsync(token).ConfigureAwait(false);
    }

    private static async Task Write(ZipArchive zip, string name, IEnumerable<string> lines,
        CancellationToken token)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        await using var stream = entry.Open();
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 32 * 1024, leaveOpen: true);
        foreach (string line in lines)
        {
            token.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
        }
    }
}
