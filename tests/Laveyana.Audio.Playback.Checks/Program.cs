using Laveyana.Audio.Playback;

internal static partial class Program
{
    private const int Rate = PlaybackFormat.SampleRate;
    private const int PauseFrames = Rate * 300 / 1000;
    private const int BlockSize = PlaybackFormat.BlockFrames;

    private static void CheckNativeOutputCounter()
    {
        NativeOutputCounter counter = default;
        Require(counter.Observe(100, 200) == 100 &&
            counter.Observe(0, 200) == 100 &&
            counter.Observe(50, 200) == 150 &&
            counter.Observe(500, 200) == 150 &&
            counter.Observe(510, 200) == 160,
            "Native counter reset or impossible progress corrupted the audible position.");
        NativeOutputCounter wrap = default;
        Require(wrap.Observe(0x70000000) == 0x70000000L &&
            wrap.Observe(0xE0000000) == 0xE0000000L &&
            wrap.Observe(0xFFFFFFF0) == 0xFFFFFFF0L &&
            wrap.Observe(0x10) == 0x100000010L,
            "Genuine unsigned counter wrap was lost.");
    }

    private static void CheckRenderMetrics()
    {
        var metrics = new PlaybackRenderMetrics();
        Require(metrics.Snapshot().Blocks == 0, "An empty audio histogram was populated.");
        long ticks = System.Diagnostics.Stopwatch.Frequency / 1000;
        metrics.Record(ticks, 1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) metrics.Record(ticks, 1024);
        Require(GC.GetAllocatedBytesForCurrentThread() == before, "Audio timing allocated managed memory.");
        metrics.Record(ticks * 70, 1024);
        var sampled = metrics.Snapshot();
        Require(sampled.Blocks == 10002 && sampled.LateBlocks == 1 &&
            sampled.MedianMs >= .999 && sampled.MedianMs <= 1.25 && sampled.MaxMs >= 69.9,
            "The audio timing histogram lost samples or missed a nominal deadline.");
        Console.WriteLine("OK: bounded allocation-free managed render histogram.");
    }

    private static async Task Main(string[] args)
    {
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
            CheckNativeOutputCounter();
#if LAVEYANA_SHARED_UI
            await CheckPlayerUiScopesAsync();
            CheckPlayerPreferenceWrites();
            CheckWaveformPreferences();
            CheckWaveformDrawing();
#endif
            CheckWaveformModule();
            await CheckWaveformDetailAsync(directory);
            CheckRenderMetrics();
            CheckPlaybackUiDiagnostics(directory);
            CheckRenderTimeline();
            CheckSystemAudioFileNames();
            await CheckImportMetadataAsync(directory);
            await CheckTrackCatalogAsync(directory);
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
            await CheckInterruptedQueueAnalysis();
            await CheckQueueAnalysisLookahead();
            await CheckCompactAnalysisPassAsync();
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
