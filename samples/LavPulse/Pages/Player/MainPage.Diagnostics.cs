using Laveyana.Audio.Playback.Telemetry;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.AudioOutput;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Diagnostics;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private DiagnosticSession _diagnostics = null!;
    private readonly DiagnosticAnomalies _diagnosticAnomalies = new();
    private readonly PlaybackRenderMetrics _diagnosticAudio = new();
    private Task _systemDiagnosticSamples = Task.CompletedTask;
    private bool _diagnosticFrames;
    private long _lastUiSample, _lastLateBlocks, _lastStarvedReads;
    private long _lastUiUpdates, _lastSpectrumDraws, _lastDrawTicks, _lastDroppedEvents;
    private long _lastCatalogSample, _lastCpuSample;
    private TimeSpan _lastCpuTime;
    private Guid? _diagnosticTransition;
#if ANDROID
    private PlatformAudioOutput? _diagnosticPlatformOutput;
    private int? _lastAndroidRoute;
    private int _lastAndroidUnderruns;
#endif

    private void InitializeDiagnostics()
    {
        var settings = Preferences.Default;
        var level = (DiagnosticLevel)settings.Get("diagnostic-level-v2",
            (int)DiagnosticOptions.MigrateLevel(settings.Get("diagnostic-level", 1)));
        var options = new DiagnosticOptions(level,
            (DiagnosticCategory)settings.Get("diagnostic-categories", (int)DiagnosticCategory.All),
            settings.Get("diagnostic-limit", 16), settings.Get("diagnostic-retention", 7),
            (DiagnosticFailureSource)settings.Get("diagnostic-failure-sources", (int)DiagnosticFailureSource.All));
        _diagnostics = new(Path.Combine(FileSystem.AppDataDirectory, "diagnostic-events-v1"),
            DiagnosticAppVersion ?? typeof(MainPage).Assembly.GetName().Version?.ToString() ?? "unknown", options);
        PlaybackUiDiagnostics.Captured += OnUiDiagnostic;
        AppDomain.CurrentDomain.UnhandledException += RecordUnhandledDiagnostic;
        TaskScheduler.UnobservedTaskException += RecordUnobservedDiagnostic;
#if ANDROID
        global::Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += RecordAndroidUnhandledDiagnostic;
#endif
        _library.AnalysisCompleted += OnDiagnosticAnalysisCompleted;
        _library.AnalysisFailed += OnDiagnosticAnalysisFailed;
        _library.AnalysisResourceWait += OnDiagnosticAnalysisWait;
        _systemDiagnosticSamples = Task.Run(() => SampleSystemAsync(_lifetime.Token));
        UpdateDiagnosticInstrumentation();
    }

    private void ChangeDiagnosticOptions(DiagnosticOptions options)
    {
        options = options.Validated;
        _diagnostics.Configure(options);
        var settings = Preferences.Default;
        settings.Set("diagnostic-level-v2", (int)options.Level);
        settings.Set("diagnostic-categories", (int)options.Categories);
        settings.Set("diagnostic-failure-sources", (int)options.FailureSources);
        settings.Set("diagnostic-limit", options.MaxMiB);
        settings.Set("diagnostic-retention", options.RetentionDays);
        UpdateDiagnosticInstrumentation();
    }

    private void RecordUnhandledDiagnostic(object sender, UnhandledExceptionEventArgs args) =>
        _diagnostics.RecordFailure("process.unhandled", args.ExceptionObject as Exception, fatal: args.IsTerminating);

    private void RecordUnobservedDiagnostic(object? sender, UnobservedTaskExceptionEventArgs args) =>
        RecordDiagnosticFailure("task.unobserved", args.Exception);

#if ANDROID
    private void RecordAndroidUnhandledDiagnostic(object? sender, global::Android.Runtime.RaiseThrowableEventArgs args) =>
        _diagnostics.RecordFailure("android.unhandled", args.Exception, fatal: true);
#endif

    private void OnUiDiagnostic(PlaybackUiEvent entry)
    {
        if (entry.Failure is { } failure)
        {
            if (entry.Area == "WinUI")
                _diagnostics.RecordFailure("ui.unhandled", failure, fatal: true);
            else
                RecordDiagnosticFailure(entry.Area, failure);
            return;
        }
        bool deck = entry.Area is "Deck" or "Waveform" or "Cover";
        var level = entry.Area switch
        {
            "Waveform" => DiagnosticLevel.Research,
            "workspace.layout" or "workspace.page.attach" => DiagnosticLevel.Extended,
            _ => DiagnosticLevel.Basic
        };
        _diagnostics.Record(DiagnosticCategory.Interface, entry.Area, operation: deck ? _diagnosticTransition : null,
            value: entry.Measurement, detail: entry.Message, level: level);
    }

    private void RecordDiagnosticFailure(string where, Exception failure, Guid? operation = null, string? track = null,
        DiagnosticFailureSource source = DiagnosticFailureSource.Application)
    {
        if (!_diagnostics.IsFailureEnabled(source)) return;
        _diagnostics.RecordFailure(where, failure, operation, track, source: source);
        if (_diagnosticAnomalies.RepeatedFailure(where, Stopwatch.GetTimestamp()))
            RecordDiagnosticAnomaly(DiagnosticCategory.Error, "errors.repeated", operation, track, detail: where, failureSource: source);
    }

    private void OnDiagnosticAnalysisFailed(TrackFile file, Exception failure)
    {
        string? track = DiagnosticTrackKey(file);
        if (failure is OperationCanceledException)
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.cancelled", track: track);
        else
            RecordDiagnosticFailure("analysis.failed", failure, track: track, source: DiagnosticFailureSource.Analyzer);
    }

    private void OnDiagnosticAnalysisWait(TrackFile file, double milliseconds, bool cacheHit)
    {
        if (!_diagnostics.IsEnabled(DiagnosticCategory.Analysis, DiagnosticLevel.Extended)) return;
        _diagnostics.Record(DiagnosticCategory.Analysis, cacheHit ? "analysis.cache-hit" : "analysis.resource-wait",
            track: DiagnosticTrackKey(file), value: milliseconds, level: DiagnosticLevel.Extended);
    }

    private void OnDiagnosticAnalysisCompleted(TrackFile file, TrackWaveform waveform, TrackAnalysisRun run)
    {
        // An empty recommendation feed can become usable after a library scan.
        if (_recommendations && !_closed) Dispatcher.Dispatch(() =>
        {
            long now = Stopwatch.GetTimestamp();
            if (!_closed && _recommendations && _recommended.Length == 0 && _recommendationRequest is null &&
                (_lastRecommendationRefresh == 0 || Stopwatch.GetElapsedTime(_lastRecommendationRefresh, now).TotalSeconds >= 10))
            {
                _lastRecommendationRefresh = now;
                _ = EnsureRecommendationsAsync(force: true);
            }
        });
        if (!_diagnostics.IsEnabled(DiagnosticCategory.Analysis)) return;
        string? track = DiagnosticTrackKey(file);
        Guid operation = Guid.NewGuid();
        _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.complete", operation, track, run.PreparationMs, detail: run.Mode);
        var rhythm = waveform.Rhythm;
        double? bpm = rhythm?.Bpm is > 0 and var estimate ? estimate : null;
        _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.rhythm", operation, track, bpm, rhythm?.Confidence,
            detail: run.AnalyzerVersion);
        string outcome = rhythm is null || bpm is null ? "no-estimate" : rhythm.HasBeatGrid ? "grid" : "low-confidence";
        _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.outcome", operation, track, detail: outcome,
            severity: outcome == "low-confidence" ? DiagnosticSeverity.Warning : DiagnosticSeverity.Information);

        if (!_diagnostics.IsEnabled(DiagnosticCategory.Analysis, DiagnosticLevel.Extended)) return;
        double duration = waveform.TotalFrames / (double)PlaybackFormat.SampleRate;
        if (run.Timing is { } timing)
        {
            var metrics = new Dictionary<string, double>
            {
                ["decodeAndFeaturesMs"] = timing.DecodeAndFeaturesMs, ["rhythmMs"] = timing.RhythmMs,
                ["finalizeMs"] = timing.FinalizeMs, ["totalMs"] = timing.TotalMs,
                ["audioSeconds"] = duration, ["sampleRateHz"] = PlaybackFormat.SampleRate,
                ["audioFrames"] = waveform.TotalFrames, ["keyWorkerLanes"] = run.ParallelKey ? 2 : 1
            };
            if (timing.TotalMs > 0) metrics["audioSecondsPerSecond"] = duration * 1000 / timing.TotalMs;
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.timing", operation, track,
                detail: run.AnalyzerVersion, level: DiagnosticLevel.Extended, metrics: metrics);
            if (duration >= 20 && timing.TotalMs > 10000 && timing.TotalMs > duration * 1000)
                RecordDiagnosticAnomaly(DiagnosticCategory.Analysis, "analysis.slower-than-realtime", operation, track,
                    timing.TotalMs, duration);
        }
        if (rhythm is not null)
        {
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.grid", operation, track,
                rhythm.BeatFrames.Length, rhythm.TransientFrames.Length, detail: rhythm.AnalysisStatus,
                level: DiagnosticLevel.Extended, metrics: new()
                {
                    ["tempoSections"] = rhythm.Sections.Length, ["predictedBeats"] = rhythm.PredictedBeatFrames.Length,
                    ["confirmedBeats"] = rhythm.BeatFrames.Length, ["candidateOnsets"] = rhythm.CandidateOnsets
                });
            int confirmed = 0, matched = 0;
            foreach (var beat in rhythm.BeatEstimates)
            {
                if (!beat.Confirmed) continue;
                confirmed++;
                if (beat.MatchedOnset) matched++;
            }
            if (confirmed >= 8 && matched < .5 * confirmed)
                RecordDiagnosticAnomaly(DiagnosticCategory.Analysis, "analysis.grid-weak-onset-agreement", operation, track, matched, confirmed);
            if (_diagnostics.IsEnabled(DiagnosticCategory.Analysis, DiagnosticLevel.Research))
                foreach (var hypothesis in rhythm.RhythmHypotheses.Take(12))
                {
                    _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.hypothesis", operation, track,
                        hypothesis.Bpm, hypothesis.PhaseConfidence, detail: hypothesis.RelativePulse, level: DiagnosticLevel.Research,
                        metrics: new()
                        {
                            ["referenceBpm"] = hypothesis.ReferenceBpm, ["tempoConfidence"] = hypothesis.TempoConfidence,
                            ["phaseConfidence"] = hypothesis.PhaseConfidence, ["score"] = hypothesis.Score,
                            ["startFrames"] = hypothesis.StartFrame, ["endFrames"] = hypothesis.EndFrame,
                            ["sampleRateHz"] = PlaybackFormat.SampleRate, ["selected"] = hypothesis.IsPreferred ? 1 : 0
                        });
                }
            if (bpm is { } primary && rhythm.RhythmHypotheses.Any(candidate => candidate.TempoConfidence >= .6 &&
                candidate.Bpm > 0 && Math.Abs(candidate.Bpm - primary) >= .25 * primary))
                RecordDiagnosticAnomaly(DiagnosticCategory.Analysis, "analysis.tempo-disagreement", operation, track, primary);
        }
        if (waveform.MusicalKey is { IsValid: true } key)
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.key", operation, track, key.Confidence, key.Correlation, detail: key.Camelot);
        if (run.DecoderBackend is { } decoder)
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.decoder", operation, track, detail: decoder);
        if (waveform.MusicProfile?.Loudness is { } loudness)
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.loudness", operation, track,
                loudness.IntegratedLufs, loudness.SamplePeakDbfs, detail: "LUFS, sample peak dBFS", level: DiagnosticLevel.Extended);
    }

    private static string? DiagnosticTrackKey(TrackFile? file)
    {
        if (file?.LocalPath is not { } path) return null;
        ReadOnlySpan<char> stem = Path.GetFileNameWithoutExtension(path.AsSpan());
        return DiagnosticText.IsTrackId(stem) ? stem.ToString() : null;
    }

    private void RecordDiagnosticAnomaly(DiagnosticCategory category, string code, Guid? operation = null, string? track = null,
        double? value = null, double? reference = null, string? detail = null, DiagnosticFailureSource? failureSource = null) =>
        _diagnostics.Record(category, code, operation, track, value, reference, detail, severity: DiagnosticSeverity.Anomaly,
            metrics: new() { ["beforeSeconds"] = 30, ["afterSeconds"] = 30 }, failureSource: failureSource);

    private void UpdateDiagnosticInstrumentation()
    {
        bool frameMetrics = _diagnostics.IsEnabled(DiagnosticCategory.Interface, DiagnosticLevel.Extended);
        _view.CollectWorkspaceMetrics = frameMetrics;
        _playback.SetIntelligentAutoMixTraceEnabled(_diagnostics.IsEnabled(DiagnosticCategory.Audio));
        if (_performance is { Running: true }) return;
        _playback.SetRenderMetrics(_diagnostics.IsEnabled(DiagnosticCategory.Audio, DiagnosticLevel.Extended)
            ? _diagnosticAudio : null);
        if (frameMetrics == _diagnosticFrames) return;
        _diagnosticFrames = frameMetrics;
        _lastUiSample = _lastUiUpdates = _lastSpectrumDraws = _lastDrawTicks = 0;
        if (frameMetrics) _view.StartFrameMeasurement();
        else _view.StopFrameMeasurement();
    }

    private long StartPageMeasurement() => _view.CollectWorkspaceMetrics ? Stopwatch.GetTimestamp() : 0;

    private void RecordPageMeasurement(long start, string page)
    {
        if (start != 0) _diagnostics.Record(DiagnosticCategory.Interface, "page.open-duration",
            value: Stopwatch.GetElapsedTime(start).TotalMilliseconds, detail: page, level: DiagnosticLevel.Extended);
    }

    private void SamplePlaybackDiagnostics()
    {
        bool collectAudio = _diagnostics.IsEnabled(DiagnosticCategory.Audio, DiagnosticLevel.Extended);
        if (!_diagnosticFrames && !collectAudio) return;
        long now = Stopwatch.GetTimestamp();
        double seconds = _lastUiSample == 0 ? 0 : Stopwatch.GetElapsedTime(_lastUiSample, now).TotalSeconds;
        if (seconds is > 0 and < 10) return;
        _lastUiSample = now;
        string? track = _shownCurrent is { } current ? DiagnosticTrackKey(_library.Find(current)) : null;
        if (_diagnosticFrames && _performance is not { Running: true })
        {
            var (callbacks, updates) = _view.FrameTimingMeasurement;
            var frame = ReadPerformanceCounters();
            double? fps = seconds > 0 && frame.Updates >= _lastUiUpdates ? (frame.Updates - _lastUiUpdates) / seconds : null;
            long draws = Math.Max(0, frame.Draws - _lastSpectrumDraws);
            double drawMs = Math.Max(0, frame.DrawTicks - _lastDrawTicks) * 1000d / Stopwatch.Frequency;
            _lastUiUpdates = frame.Updates;
            _lastSpectrumDraws = frame.Draws;
            _lastDrawTicks = frame.DrawTicks;
            int fpsLimit = (int)_settings.SpectrumFrameRate;
            double refresh = 0;
            try { refresh = DeviceDisplay.Current.MainDisplayInfo.RefreshRate; }
            catch (NotSupportedException) { }
            double target = DiagnosticAnomalies.FrameTarget(refresh, fpsLimit);
            var metrics = FrameMetrics(updates);
            metrics["targetLimitFps"] = fpsLimit;
            if (double.IsFinite(refresh) && refresh > 0) metrics["displayRefreshHz"] = refresh;
            if (target > 0) metrics["targetFps"] = target;
            metrics["spectrumDraws"] = draws;
            if (draws > 0) metrics["spectrumMeanDrawMs"] = drawMs / draws;
            if (fps.HasValue) metrics["managedUpdatesFps"] = fps.Value;
            _diagnostics.Record(DiagnosticCategory.Interface, "frames.callback", _diagnosticTransition, track,
                callbacks.P95Ms, callbacks.P99Ms, metrics: FrameMetrics(callbacks));
            _diagnostics.Record(DiagnosticCategory.Interface, "frames.update", _diagnosticTransition, track,
                updates.P95Ms, updates.P99Ms, metrics: metrics);
            _diagnostics.Record(DiagnosticCategory.Interface, "window.size", value: _view.Width, secondary: _view.Height,
                detail: _view.Width > _view.Height ? "landscape" : "portrait");
            if (_diagnosticAnomalies.FrameRate(fps ?? double.NaN,
                    _worker is not null && _settings.ShowSpectrum && IsPlayerVisible ? target : 0, now) is { } change)
                RecordDiagnosticAnomaly(DiagnosticCategory.Interface, change, _diagnosticTransition, track, fps, target);
        }
        if (collectAudio && _performance is not { Running: true })
        {
            var audio = _diagnosticAudio.Snapshot();
            var pcm = _playback.PcmPrefetch;
            _diagnostics.Record(DiagnosticCategory.Audio, "render.timing", _diagnosticTransition, track, audio.P95Ms, audio.P99Ms,
                metrics: new Dictionary<string, double>
                {
                    ["samples"] = audio.Blocks, ["p50Ms"] = audio.MedianMs, ["p95Ms"] = audio.P95Ms,
                    ["p99Ms"] = audio.P99Ms, ["maxMs"] = audio.MaxMs, ["lateBlocks"] = audio.LateBlocks,
                    ["sampleRateHz"] = PlaybackFormat.SampleRate, ["channels"] = PlaybackFormat.Channels,
                    ["maxBlockFrames"] = PlaybackFormat.BlockFrames, ["pcmSourceFrames"] = pcm.SourceFrames,
                    ["pcmSilenceFrames"] = pcm.SilenceFrames, ["pcmStarvedReads"] = pcm.StarvedReads
                }.WithTail(audio.Blocks, audio.P999Ms));
            if (audio.LateBlocks > _lastLateBlocks && seconds > 0)
                RecordDiagnosticAnomaly(DiagnosticCategory.Audio, "render.deadline-miss", _diagnosticTransition, track,
                    audio.LateBlocks - _lastLateBlocks);
            if (pcm.StarvedReads > _lastStarvedReads && seconds > 0)
                RecordDiagnosticAnomaly(DiagnosticCategory.Audio, "pcm.starvation", _diagnosticTransition, track,
                    pcm.StarvedReads - _lastStarvedReads);
            _lastLateBlocks = audio.LateBlocks;
            _lastStarvedReads = pcm.StarvedReads;
#if ANDROID
            if (_diagnosticPlatformOutput?.ReadDiagnostics() is { } device)
            {
                var native = new Dictionary<string, double> { ["bufferFrames"] = device.BufferFrames, ["sampleRateHz"] = PlaybackFormat.SampleRate };
                if (device.Underruns is int underruns)
                {
                    native["underruns"] = underruns;
                    if (underruns > _lastAndroidUnderruns)
                        RecordDiagnosticAnomaly(DiagnosticCategory.Audio, "audiotrack.underrun", value: underruns - _lastAndroidUnderruns);
                    _lastAndroidUnderruns = underruns;
                }
                if (device.DeviceType is int route)
                {
                    native["routeType"] = route;
                    if (_lastAndroidRoute is int previous && previous != route)
                        _diagnostics.Record(DiagnosticCategory.Audio, "audiotrack.route-changed", value: route, secondary: previous);
                    _lastAndroidRoute = route;
                }
                _diagnostics.Record(DiagnosticCategory.Audio, "audiotrack.output", metrics: native);
            }
#endif
        }
    }

    private static Dictionary<string, double> FrameMetrics(UiFrameTiming timing) => new Dictionary<string, double>
    {
        ["samples"] = timing.Samples, ["p50Ms"] = timing.P50Ms, ["p95Ms"] = timing.P95Ms,
        ["p99Ms"] = timing.P99Ms, ["maxMs"] = timing.MaxMs,
        ["overBudget30Fps"] = timing.OverBudget30Fps, ["overBudget60Fps"] = timing.OverBudget60Fps,
        ["overBudget90Fps"] = timing.OverBudget90Fps, ["overBudget120Fps"] = timing.OverBudget120Fps
    }.WithTail(timing.Samples, timing.P999Ms);

    private void RecordDiagnosticState(string reason)
    {
        if (!_diagnostics.IsEnabled(DiagnosticCategory.System, DiagnosticLevel.Minimal)) return;
        var snapshot = _playback.PresentedSnapshot;
        var transitions = _playback.IntelligentAutoMixCounts;
        _diagnostics.Record(DiagnosticCategory.System, "player.state", detail: reason, level: DiagnosticLevel.Minimal, metrics: new()
        {
            ["playing"] = _worker is null ? 0 : 1, ["visible"] = _windowVisible ? 1 : 0, ["queueTracks"] = _queue.Tracks.Count,
            ["currentFrames"] = snapshot.Current?.Position ?? 0, ["incomingFrames"] = snapshot.Incoming?.Position ?? 0,
            ["incomingDeckActive"] = snapshot.Incoming.HasValue ? 1 : 0, ["sampleRateHz"] = PlaybackFormat.SampleRate,
            ["autoMix"] = _settings.AutoMix ? 1 : 0, ["crossfadeMs"] = _settings.CrossfadeMilliseconds,
            ["intelligentAutoMix"] = _settings.IntelligentAutoMix ? 1 : 0,
            ["intelligentAutoMixEnabled"] = _settings.AutoMix && _settings.IntelligentAutoMix ? 1 : 0,
            ["intelligentAutoMixEnhancedEnabled"] = _settings.AutoMix && _settings.IntelligentAutoMix ? 1 : 0,
            ["intelligentManualMixEnabled"] = _settings.IntelligentAutoMix ? 1 : 0,
            ["continuousMasterTempo"] = _settings.ContinuousMasterTempo ? 1 : 0,
            ["recommendationMode"] = _recommendations ? 1 : 0, ["recommendationCount"] = _recommendationFiles.Length,
            ["intelligentAutoMixAlignedStarted"] = transitions.AlignedStarted,
            ["intelligentAutoMixFallbackStarted"] = transitions.FallbackStarted
        });
    }

    private async Task SampleSystemAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            try { await _diagnostics.ObservePreviousSessionAsync(token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { RecordDiagnosticFailure("diagnostics.read-previous", ex); }
            do
            {
                if (_diagnostics.IsEnabled(DiagnosticCategory.System))
                {
                    try { SampleSystemDiagnostics(); }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
                    { RecordDiagnosticFailure("diagnostics.system-sample", ex); }
                }
                if (_diagnostics.IsEnabled(DiagnosticCategory.Catalog, DiagnosticLevel.Extended))
                {
                    try { SampleCatalogDiagnostics(token); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { RecordDiagnosticFailure("files.catalog-sample", ex); }
                }
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void SampleSystemDiagnostics()
    {
        long managed = GC.GetTotalMemory(false);
        var info = GC.GetGCMemoryInfo();
        long resident;
        try { resident = Environment.WorkingSet; }
        catch (PlatformNotSupportedException) { resident = 0; }
        _diagnostics.Record(DiagnosticCategory.System, "system.memory", value: managed, secondary: resident, metrics: new()
        {
            ["managedBytes"] = managed, ["workingSetBytes"] = resident, ["heapBytes"] = info.HeapSizeBytes,
            ["committedBytes"] = info.TotalCommittedBytes, ["gcAvailableBytes"] = info.TotalAvailableMemoryBytes,
            ["totalManagedAllocatedBytes"] = GC.GetTotalAllocatedBytes(false),
            ["gen0Collections"] = GC.CollectionCount(0), ["gen1Collections"] = GC.CollectionCount(1),
            ["gen2Collections"] = GC.CollectionCount(2)
        });
        if (_diagnostics.IsEnabled(DiagnosticCategory.System, DiagnosticLevel.Extended)) SampleProcessDiagnostics();
        long dropped = _diagnostics.DroppedRecords;
        if (dropped > _lastDroppedEvents)
            RecordDiagnosticAnomaly(DiagnosticCategory.System, "journal.overflow", value: dropped - _lastDroppedEvents);
        _lastDroppedEvents = dropped;
        if (_diagnosticAnomalies.MemoryGrowth(resident, Stopwatch.GetTimestamp()))
            RecordDiagnosticAnomaly(DiagnosticCategory.System, "system.sustained-memory-growth", value: resident);
    }

    private void SampleProcessDiagnostics()
    {
        using var process = Process.GetCurrentProcess();
        long now = Stopwatch.GetTimestamp();
        var cpu = process.TotalProcessorTime;
        double elapsed = _lastCpuSample == 0 ? 0 : Stopwatch.GetElapsedTime(_lastCpuSample, now).TotalSeconds;
        var metrics = new Dictionary<string, double>();
        if (elapsed > 0) metrics["normalizedCpuPercent"] = Math.Clamp(
            (cpu - _lastCpuTime).TotalSeconds * 100 / (elapsed * Environment.ProcessorCount), 0, 100);
        _lastCpuSample = now;
        _lastCpuTime = cpu;
        if (OperatingSystem.IsWindows())
        {
            metrics["processPrivateBytes"] = process.PrivateMemorySize64;
            metrics["processThreads"] = process.Threads.Count;
            metrics["processHandles"] = process.HandleCount;
        }
        if (metrics.Count > 0)
            _diagnostics.Record(DiagnosticCategory.System, "system.resources", level: DiagnosticLevel.Extended, metrics: metrics);
    }

    private void SampleCatalogDiagnostics(CancellationToken token)
    {
        var (tracks, analyzed, restoredPcm) = _trackStore.DiagnosticCounts();
        var (prepared, analyzing, work) = _library.DiagnosticWorkCounts();
        _diagnostics.Record(DiagnosticCategory.Catalog, "library.counts", value: tracks, secondary: analyzed, metrics: new()
        {
            ["libraryRows"] = tracks, ["knownAnalyses"] = analyzed, ["restoredPcmEntries"] = restoredPcm,
            ["preparedEntries"] = prepared, ["analyzingTracks"] = analyzing, ["backgroundTasks"] = work
        });
        var resources = _library.ComputeUsageSnapshot();
        _diagnostics.Record(DiagnosticCategory.System, "compute.admission", level: DiagnosticLevel.Extended, metrics: new()
        {
            ["budget"] = PlayerSettings.ResolveComputeBudget(_settings.ComputeBudget),
            ["ordinaryBudget"] = resources.Budget, ["ordinaryActive"] = resources.OrdinaryActive,
            ["scans"] = resources.Scans, ["preparations"] = resources.Preparations,
            ["auxiliary"] = resources.Auxiliary, ["helpers"] = resources.Helpers,
            ["waitingOrdinary"] = resources.WaitingOrdinary, ["waitingPreparations"] = resources.WaitingPreparations,
            ["waitingPriority"] = resources.WaitingPriority
        });
        long now = Stopwatch.GetTimestamp();
        if (_lastCatalogSample != 0 && Stopwatch.GetElapsedTime(_lastCatalogSample, now).TotalMinutes < 5) return;
        _lastCatalogSample = now;
        var (media, analysis, pcm, partial) = _trackStore.DiagnosticStorageBytes(token);
        _diagnostics.Record(DiagnosticCategory.Catalog, "library.storage", detail: partial ? "scan-limit" : null,
            level: DiagnosticLevel.Extended, metrics: new()
            {
                ["mediaBytes"] = media, ["analysisCacheBytes"] = analysis, ["pcmCacheBytes"] = pcm,
                ["partial"] = partial ? 1 : 0
            });
    }

    private DiagnosticArchiveContext ReadDiagnosticContext()
    {
        static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
        var assembly = typeof(MainPage).Assembly;
        string? commit = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "LavPulseCommit")?.Value;
        string graphics, audio;
        long? physicalMemory = null;
#if WINDOWS
        graphics = "WinUI 3 / MAUI Graphics";
        audio = "WaveOut";
#elif ANDROID
        graphics = "Android / MAUI Graphics";
        audio = "AudioTrack";
        if (global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.ActivityService)
            is global::Android.App.ActivityManager manager)
        {
            using var memory = new global::Android.App.ActivityManager.MemoryInfo();
            manager.GetMemoryInfo(memory);
            physicalMemory = memory.TotalMem;
        }
#else
        graphics = "Apple / MAUI Graphics";
        audio = "AVAudioEngine";
#endif
        var environment = DiagnosticEnvironment.Read(DiagnosticAppVersion ?? assembly.GetName().Version?.ToString() ?? "unknown",
            commit, graphics, audio, physicalMemory, new()
            {
                ["LavPulse.Controls"] = typeof(PlayerView).Assembly.GetName().Version?.ToString() ?? "unknown",
                ["Laveyana.Audio.Playback"] = typeof(PlaybackFormat).Assembly.GetName().Version?.ToString() ?? "unknown",
                ["Laveyana.Maui.UI"] = typeof(Laveyana.Maui.UI.Controls.Ui).Assembly.GetName().Version?.ToString() ?? "unknown"
            });
        var transitions = _playback.CaptureIntelligentAutoMixDiagnostics();
        var configuration = new Dictionary<string, string>
        {
            ["diagnosticLevel"] = _diagnostics.Options.Level.ToString(),
            ["diagnosticStorageMiB"] = Number(_diagnostics.Options.MaxMiB),
            ["diagnosticRetentionDays"] = Number(_diagnostics.Options.RetentionDays),
            ["analysisParallelism"] = Number(_library.AnalysisParallelismSnapshot().Limit),
            ["computeOrdinaryBudgetActive"] = Number(_library.AnalysisParallelismSnapshot().Limit),
            ["computeBudgetRequested"] = Number(_settings.ComputeBudget),
            ["computeBudgetEffective"] = Number(PlayerSettings.ResolveComputeBudget(_settings.ComputeBudget)),
            ["queueAnalysisLookahead"] = Number(_settings.QueueAnalysisLookahead),
            ["queuePcmLookahead"] = Number(_settings.QueuePcmLookahead),
            ["sampleRateHz"] = Number(PlaybackFormat.SampleRate), ["channels"] = Number(PlaybackFormat.Channels),
            ["maxBlockFrames"] = Number(PlaybackFormat.BlockFrames), ["spectrumFftLength"] = "4096",
            ["spectrumLimitFps"] = _settings.SpectrumFrameRate.ToString(), ["spectrumEnabled"] = _settings.ShowSpectrum.ToString(),
            ["autoMix"] = _settings.AutoMix.ToString(), ["crossfadeMs"] = Number(_settings.CrossfadeMilliseconds),
            ["intelligentAutoMix"] = _settings.IntelligentAutoMix.ToString(),
            ["intelligentAutoMixEnabled"] = (_settings.AutoMix && _settings.IntelligentAutoMix).ToString(),
            ["intelligentAutoMixEnhancedEnabled"] = (_settings.AutoMix && _settings.IntelligentAutoMix).ToString(),
            ["intelligentManualMixEnabled"] = _settings.IntelligentAutoMix.ToString(),
            ["continuousMasterTempo"] = _settings.ContinuousMasterTempo.ToString(),
            ["masterTempoEnabled"] = _playback.MasterTempo.Enabled.ToString(),
            ["masterTempoTargetBpm"] = _playback.MasterTempo.TargetBpm?.ToString("R", CultureInfo.InvariantCulture) ?? "unknown",
            ["masterTempoEffectiveBpm"] = _playback.MasterTempo.EffectiveBpm?.ToString("R", CultureInfo.InvariantCulture) ?? "unknown",
            ["recommendationMode"] = _recommendations.ToString(),
            ["recommendationCount"] = Number(_recommendationFiles.Length),
            ["visualDelayMs"] = Number(_settings.VisualDelayMilliseconds),
            ["visualDelayMode"] = _settings.VisualDelayMode.ToString(),
            ["visualDelayCorrectionMs"] = Number(_settings.VisualDelayCorrectionMilliseconds),
            ["visualDelayTargetMs"] = Number(Math.Max(0, _visualDelayTarget)),
            ["visualDelayEffectiveMs"] = Number(_playback.EffectiveVisualDelayMilliseconds),
            ["visualDelayResidualMs"] = _visualResidual is int residual ? Number(residual) : "unknown",
            ["normalizeLoudness"] = _settings.NormalizeLoudness.ToString(),
            ["theme"] = _settings.Theme.ToString(), ["waveformMode"] = _settings.DetailedWaveform.ToString(),
#if WINDOWS
            ["waveOutDesiredLatencyMs"] = Number(PlatformAudioOutput.DesiredLatencyMs),
            ["waveOutBufferCount"] = Number(PlatformAudioOutput.BufferCount),
#endif
        };
        DiagnosticSession.AddIntelligentAutoMixConfiguration(configuration, transitions);
        return new(environment, configuration, transitions);
    }

    private async Task CloseDiagnosticsAsync()
    {
        _playback.SetIntelligentAutoMixTraceEnabled(false);
        PlaybackUiDiagnostics.Captured -= OnUiDiagnostic;
        AppDomain.CurrentDomain.UnhandledException -= RecordUnhandledDiagnostic;
        TaskScheduler.UnobservedTaskException -= RecordUnobservedDiagnostic;
#if ANDROID
        global::Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser -= RecordAndroidUnhandledDiagnostic;
#endif
        _library.AnalysisCompleted -= OnDiagnosticAnalysisCompleted;
        _library.AnalysisFailed -= OnDiagnosticAnalysisFailed;
        _library.AnalysisResourceWait -= OnDiagnosticAnalysisWait;
        await _systemDiagnosticSamples.ConfigureAwait(false);
        await _diagnostics.DisposeAsync().ConfigureAwait(false);
    }
}

file static class DiagnosticMetricExtensions
{
    internal static Dictionary<string, double> WithTail(this Dictionary<string, double> metrics, long samples, double p999Ms)
    {
        if (samples >= 1000) metrics["p999Ms"] = p999Ms;
        return metrics;
    }
}





