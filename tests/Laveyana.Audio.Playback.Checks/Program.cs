using Laveyana.Audio.Playback;

internal static partial class Program
{
    private const int Rate = PlaybackFormat.SampleRate;
    private const int PauseFrames = Rate * 300 / 1000;
    private const int BlockSize = PlaybackFormat.BlockFrames;

    private static async Task Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--automix-study")
        {
            if (args is ["--automix-study", var archive])
                Environment.ExitCode = AutomixStudyReplay.Run(archive);
            else
            {
                Console.Error.WriteLine("Usage: --automix-study <diagnostic-report.zip>");
                Environment.ExitCode = 2;
            }
            return;
        }
        if (args is ["--analysis-baseline", var baselinePlan, var baselineOutput])
        {
            try { await AnalysisBaselineReplay.RunAsync(baselinePlan, baselineOutput); }
            catch (OperationCanceledException) { Environment.ExitCode = 130; }
            return;
        }
        if (args is ["--diagnostics-benchmark"])
        {
            await RunDiagnosticBenchmarkAsync();
            return;
        }
        if (args is ["--rhythm-sequence-infer", var weights, var features, var activations])
        {
            try { RhythmTemporalReplay.Run(weights, features, activations); }
            catch (OperationCanceledException) { Environment.ExitCode = 130; }
            return;
        }
        if (args is ["--rhythm-sequence-grid", var gridWeights, var input, var output])
        {
            try { RhythmTemporalReplay.Run(gridWeights, input, output, decode: true); }
            catch (OperationCanceledException) { Environment.ExitCode = 130; }
            return;
        }
        if (args.Length >= 2 && args[0] is "--rhythm-report" or "--rhythm-report-fixed-window" or "--rhythm-report-phase")
        {
            bool fixedObservationWindow = args[0] != "--rhythm-report";
            bool refinePhase = args[0] == "--rhythm-report-phase";
            foreach (string archive in args.Skip(1)) RhythmReportReplay.Run(archive, fixedObservationWindow, refinePhase);
            return;
        }
        string directory = Directory.CreateTempSubdirectory("lavpulse-checks-").FullName;
        try
        {
            ModuleCompatibilityChecks.Run();
            AutomixStudyChecks.Run(directory);
            CheckAutomixRenderAcceptance(directory);
            CheckManualDeckPreparation(directory);
            CheckFourDeckDj(directory);
            CheckAdaptiveMixAudio(directory);
            CheckEnhancedAutomix(directory);
            await CheckAutomixReadinessAsync(directory);
            TelemetryChecks.Run();
#if LAVEYANA_SHARED_UI
            await CheckPlayerUiScopesAsync();
            CheckPlayerPreferenceWrites();
            CheckWaveformPreferences();
            CheckWaveformDrawing();
#endif
            CheckWaveformModule();
            await CheckWaveformDetailAsync(directory);
            CheckPlaybackUiDiagnostics(directory);
            CheckSystemAudioFileNames();
            await CheckImportMetadataAsync(directory);
            await CheckTrackCatalogAsync(directory);
            await CatalogChecks.RunAsync();
            foreach (var legacy in CatalogChecks.LegacyTypes)
                Require(Type.GetType(legacy.FullName + ", Laveyana.Audio.Playback") == legacy,
                    "Legacy catalog type did not resolve through Playback: " + legacy.Name);
            await CheckContinuousDiagnosticsAsync(directory);
            CheckOperationNotifications();
            CheckQueuePreservesOrderOnDirectSelection();
            CheckQueueChangesDuringPreparation();
            CheckQueuePublication();
            CheckQueueClear();
            CheckQueueViewport();
            CheckTrackListLayout();
            CheckWorkspaceNavigationAndDrafts();
            CheckQueueMarqueeMotion();
            await CheckManualScanControlsAsync();
            await CheckQueueAnalysisLookahead();
            MetadataChecks.CheckMp3AudioInfo();
            MetadataChecks.CheckPublicContract();
            foreach (var legacy in new[] { typeof(TrackMetadata), typeof(TrackAudioInfo), typeof(TrackChannelMode) })
                Require(Type.GetType(legacy.FullName + ", Laveyana.Audio.Playback") == legacy,
                    "Legacy metadata type did not resolve through Playback.");
            MusicProfileChecks.Run();
            DiagnosticsChecks.Run();
            EqualizerChecks.Run();
            TransitionChecks.Run();
            Require(Type.GetType("Laveyana.Audio.Playback.EqualizerSettings, Laveyana.Audio.Playback") == typeof(EqualizerSettings),
                "Legacy equalizer settings type did not resolve through Playback.");
            CheckRhythmFacade();
            CheckRhythmContinuity();
            CheckLinearLagDots();
            CheckDiscretePhaseCosts();
            CheckAuditFirWindow();
            CheckRhythmPhaseRefinement();
            CheckTemporalObservations();
            CheckRhythmSequenceGrid();
            await TrackPreparationChecks.RunAsync(directory);
            await AnalysisBaselineReplay.CheckAsync(directory);
            await LocalTrackStoreChecks.RunAsync(directory);
            CheckAnalysisFeedbackWheel();
            await CheckTrackReportBundleAsync(directory);
            CheckAdaptiveGrid();
            CheckSpectrumCaptureToggle();
            CheckDistinctSpectrumBands();
            Console.WriteLine("OK: MP3 stream properties.");
            CachedTrack first = MakeTrack(directory, "first", left: 8192, right: 0);
            CachedTrack second = MakeTrack(directory, "second", left: 0, right: 8192);
            MusicProfileChecks.CheckNormalization(first, second);
            await CheckPlaybackSessionFailureCleanup(first);
            MetadataChecks.CheckMp3ArtworkSelection();
            CheckSingleInputMixer();
            DecodingChecks.CheckPcm16Conversion();
            DecodingChecks.CheckPublicEntryPoint();
            Require(Type.GetType("Laveyana.Audio.Playback.Pcm16, Laveyana.Audio.Playback") == typeof(Pcm16),
                "Legacy PCM16 type did not resolve through Playback.");
            Console.WriteLine("OK: ID3 artwork and PCM conversion and mixing.");
            CheckAudioPresentationHistory(first, second);
            await CheckAudibleQueueSnapshot(first, second);
            await CheckPauseAndResume(first, second, duringMix: false);
            await CheckPauseAndResume(first, second, duringMix: true);
            CheckShortTrack();
            await CheckStartupAndRate(first, second);
            await CheckFeedSelection(first, second);
            await CheckReplaceSuccessor(first, second);
            await CheckClearingPlaybackSuccessor(first, second);
            await CheckRepeatOne(first, second);
            CheckCrossfadeVectorParity();
            await CheckCrossfadePublication(first, second);
            await CheckConcurrentQueueControl(first);
            await CheckStressAsync(directory, first, second);
            await CheckProductionPrefetch(directory, first, second);
            await CheckMasterEqualizer(directory);
            SpectrumFrameClockChecks.Run();
            Console.WriteLine("OK: transport envelopes, speed, queue transitions, repeat one, and filtered master output and spectrum.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}




