using System.Diagnostics;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Diagnostics;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private DiagnosticSession _diagnostics = null!;
    private readonly PlaybackRenderMetrics _diagnosticAudio = new();
    private Task _systemDiagnosticSamples = Task.CompletedTask;
    private bool _diagnosticFrames;
    private long _lastUiSample;
    private Guid? _diagnosticTransition;

    private void InitializeDiagnostics()
    {
        var settings = Preferences.Default;
        var options = new DiagnosticOptions((DiagnosticLevel)Math.Clamp(settings.Get("diagnostic-level", 1), 0, 3),
            (DiagnosticCategory)settings.Get("diagnostic-categories", (int)DiagnosticCategory.All),
            settings.Get("diagnostic-limit", 16), settings.Get("diagnostic-retention", 7));
        _diagnostics = new(Path.Combine(FileSystem.AppDataDirectory, "diagnostic-events-v1"),
            DiagnosticAppVersion ?? typeof(MainPage).Assembly.GetName().Version?.ToString() ?? "unknown", options);
        PlaybackUiDiagnostics.Captured += OnUiDiagnostic;
        AppDomain.CurrentDomain.UnhandledException += RecordUnhandledDiagnostic;
        _library.AnalysisCompleted += OnDiagnosticAnalysisCompleted;
        _systemDiagnosticSamples = Task.Run(() => SampleSystemAsync(_lifetime.Token));
        UpdateDiagnosticInstrumentation();
    }

    private void ChangeDiagnosticOptions(DiagnosticOptions options)
    {
        _diagnostics.Configure(options);
        var settings = Preferences.Default;
        settings.Set("diagnostic-level", (int)options.Level);
        settings.Set("diagnostic-categories", (int)options.Categories);
        settings.Set("diagnostic-limit", options.MaxMiB);
        settings.Set("diagnostic-retention", options.RetentionDays);
        UpdateDiagnosticInstrumentation();
    }

    private void RecordUnhandledDiagnostic(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception ex) RecordDiagnosticFailure("process.unhandled", ex);
        else _diagnostics.Record(DiagnosticCategory.Error, "process.unhandled");
    }

    private void OnUiDiagnostic(PlaybackUiEvent entry)
    {
        if (entry.Failure is { } failure)
        {
            RecordDiagnosticFailure(entry.Area, failure);
            return;
        }
        bool deck = entry.Area is "Deck" or "Waveform" or "Cover";
        var level = entry.Area == "Waveform" ? DiagnosticLevel.Research : DiagnosticLevel.Basic;
        _diagnostics.Record(DiagnosticCategory.Interface, entry.Area, operation: deck ? _diagnosticTransition : null,
            value: entry.Measurement, detail: entry.Message, level: level);
    }

    private void RecordDiagnosticFailure(string where, Exception failure, Guid? operation = null) =>
        _diagnostics.Record(DiagnosticCategory.Error, where, operation, value: failure.HResult, detail: failure.GetType().FullName);

    private void OnDiagnosticAnalysisCompleted(TrackFile file, TrackWaveform waveform, TrackAnalysisRun run)
    {
        if (!_diagnostics.IsEnabled(DiagnosticCategory.Analysis)) return;
        string? track = DiagnosticTrackKey(file);
        Guid operation = Guid.NewGuid();
        _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.complete", operation, track, run.PreparationMs, detail: run.Mode);
        var rhythm = waveform.Rhythm;
        _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.rhythm", operation, track, rhythm?.Bpm, rhythm?.Confidence,
            detail: run.AnalyzerVersion);
        if (!_diagnostics.IsEnabled(DiagnosticCategory.Analysis, DiagnosticLevel.Extended)) return;
        if (run.Timing is { } timing)
        {
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.stages", operation, track, timing.DecodeAndFeaturesMs, timing.RhythmMs);
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.finish-time", operation, track, timing.FinalizeMs, timing.TotalMs);
        }
        if (rhythm is not null)
        {
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.grid", operation, track,
                rhythm.BeatFrames.Length, rhythm.TransientFrames.Length, detail: rhythm.AnalysisStatus);
            if (_diagnostics.IsEnabled(DiagnosticCategory.Analysis, DiagnosticLevel.Research))
                foreach (var hypothesis in rhythm.RhythmHypotheses.Take(8))
                    _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.hypothesis", operation, track,
                        hypothesis.Bpm, hypothesis.PhaseConfidence);
        }
        if (waveform.MusicalKey is { IsValid: true } key)
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.key", operation, track, key.Confidence, key.Correlation, detail: key.Camelot);
        if (run.DecoderBackend is { } decoder)
            _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.decoder", operation, track, detail: decoder);
    }

    private static string? DiagnosticTrackKey(TrackFile? file)
    {
        if (file?.LocalPath is not { } path) return null;
        ReadOnlySpan<char> stem = Path.GetFileNameWithoutExtension(path.AsSpan());
        if (stem.Length != 32) return null;
        foreach (char character in stem)
            if (!char.IsAsciiHexDigit(character)) return null;
        return stem.ToString();
    }

    private void UpdateDiagnosticInstrumentation()
    {
        if (_performance is { Running: true }) return;
        _playback.SetRenderMetrics(_diagnostics.IsEnabled(DiagnosticCategory.Audio, DiagnosticLevel.Extended)
            ? _diagnosticAudio : null);
        bool frameMetrics = _diagnostics.IsEnabled(DiagnosticCategory.Interface, DiagnosticLevel.Extended);
        if (frameMetrics == _diagnosticFrames) return;
        _diagnosticFrames = frameMetrics;
        if (frameMetrics) _view.StartFrameMeasurement();
        else _view.StopFrameMeasurement();
    }

    private void SamplePlaybackDiagnostics()
    {
        if (!_diagnostics.IsEnabled(DiagnosticCategory.Interface, DiagnosticLevel.Extended) &&
            !_diagnostics.IsEnabled(DiagnosticCategory.Audio, DiagnosticLevel.Extended)) return;
        long now = Stopwatch.GetTimestamp();
        if (_lastUiSample != 0 && Stopwatch.GetElapsedTime(_lastUiSample, now) < TimeSpan.FromSeconds(10)) return;
        _lastUiSample = now;
        string? track = _shownCurrent is { } current ? DiagnosticTrackKey(_library.Find(current)) : null;
        if (_diagnosticFrames && _performance is not { Running: true })
        {
            var (callbacks, updates) = _view.FrameTimingMeasurement;
            _diagnostics.Record(DiagnosticCategory.Interface, "frames.callback", _diagnosticTransition, track, callbacks.P95Ms, callbacks.P99Ms);
            _diagnostics.Record(DiagnosticCategory.Interface, "frames.update", _diagnosticTransition, track, updates.P95Ms, updates.P99Ms);
            _diagnostics.Record(DiagnosticCategory.Interface, "frames.samples", _diagnosticTransition, track, callbacks.Samples, updates.Samples);
            _diagnostics.Record(DiagnosticCategory.Interface, "window.size", value: _view.Width, secondary: _view.Height);
        }
        if (_diagnostics.IsEnabled(DiagnosticCategory.Audio, DiagnosticLevel.Extended))
        {
            var audio = _diagnosticAudio.Snapshot();
            var pcm = _playback.PcmPrefetch;
            _diagnostics.Record(DiagnosticCategory.Audio, "render.timing", _diagnosticTransition, track, audio.P95Ms, audio.P99Ms);
            _diagnostics.Record(DiagnosticCategory.Audio, "render.blocks", _diagnosticTransition, track, audio.Blocks, audio.LateBlocks);
            _diagnostics.Record(DiagnosticCategory.Audio, "pcm.prefetch", _diagnosticTransition, track, pcm.StarvedReads, pcm.SilenceFrames);
        }
    }

    private async Task SampleSystemAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            await _diagnostics.ObservePreviousSessionAsync(token).ConfigureAwait(false);
            do
            {
                if (!_diagnostics.IsEnabled(DiagnosticCategory.System)) continue;
                _diagnostics.Record(DiagnosticCategory.System, "system.memory", value: GC.GetTotalMemory(false),
                    secondary: GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
                _diagnostics.Record(DiagnosticCategory.System, "system.process", value: Environment.WorkingSet,
                    secondary: Environment.ProcessorCount);
                _diagnostics.Record(DiagnosticCategory.System, "system.gc", value: GC.CollectionCount(0),
                    secondary: GC.CollectionCount(2), level: DiagnosticLevel.Extended);
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { RecordDiagnosticFailure("diagnostics.system-sample", ex); }
    }

    private async Task CloseDiagnosticsAsync()
    {
        PlaybackUiDiagnostics.Captured -= OnUiDiagnostic;
        AppDomain.CurrentDomain.UnhandledException -= RecordUnhandledDiagnostic;
        _library.AnalysisCompleted -= OnDiagnosticAnalysisCompleted;
        await _systemDiagnosticSamples.ConfigureAwait(false);
        await _diagnostics.DisposeAsync().ConfigureAwait(false);
    }
}
