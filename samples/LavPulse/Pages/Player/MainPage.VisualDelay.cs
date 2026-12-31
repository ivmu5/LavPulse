using System.Diagnostics;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.AudioOutput;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private PlatformAudioOutput? _visualDelayOutput;
    private Task _visualDelaySample = Task.CompletedTask;
    private int? _visualResidual;
    private int _visualDelayTarget = -1;
    private string _visualDelayDescription = "Аудиовыход не определён.";
#if ANDROID
    private long _lastVisualDelaySample;
    private long _lastVisualTimestampSample;
    private long _visualDelayGeneration;
    private readonly VisualDelayEstimator _visualDelayEstimator = new();
#endif

    private void SetVisualDelayOutput(PlatformAudioOutput? output)
    {
        _visualDelayOutput = output;
        ResetVisualDelayEstimate();
        _visualDelayDescription = output is null ? "Аудиовыход не активен." :
#if ANDROID
            "AudioTrack: определение маршрута…";
#else
            "Позиция аудиовыхода учитывается; остаточная задержка и активный маршрут не определены.";
#endif
        ApplyVisualDelay();
    }

    private void ResetVisualDelayEstimate()
    {
        _visualResidual = null;
#if ANDROID
        _visualDelayGeneration++;
        _lastVisualDelaySample = _lastVisualTimestampSample = 0;
        _visualDelayEstimator.Reset();
#endif
    }

    private void ApplyVisualDelay()
    {
        int delay = VisualDelayPolicy.Resolve(_settings.VisualDelayMode, _settings.VisualDelayMilliseconds,
            _settings.VisualDelayCorrectionMilliseconds, _visualResidual);
        if (delay != _visualDelayTarget)
        {
            if (_worker is not null) _playback.SetVisualDelayGradually(delay);
            else _playback.SetVisualDelay(delay);
            _visualDelayTarget = delay;
            if (_diagnostics.IsEnabled(Diagnostics.DiagnosticCategory.Audio))
                _diagnostics.Record(Diagnostics.DiagnosticCategory.Audio, "audio.visual-delay.target",
                    value: delay, secondary: _playback.EffectiveVisualDelayMilliseconds);
        }
        if (_view.Panel is PlayerSettingsPanel settings)
            settings.UpdateVisualDelaySource(_visualDelayDescription);
    }

    private void SampleVisualDelay()
    {
#if ANDROID
        if (_closed || !_windowVisible || _visualDelayOutput is not { } output ||
            !_visualDelaySample.IsCompleted) return;
        long now = Stopwatch.GetTimestamp();
        if (_lastVisualDelaySample != 0 && Stopwatch.GetElapsedTime(_lastVisualDelaySample, now).TotalSeconds < 1) return;
        _lastVisualDelaySample = now;
        // During warmup sample once per second; after stabilization poll the
        // timestamp every ten seconds, while still observing route changes.
        bool refresh = _visualDelayEstimator.NeedsWarmup || _lastVisualTimestampSample == 0 ||
            Stopwatch.GetElapsedTime(_lastVisualTimestampSample, now).TotalSeconds >= 10;
        _visualDelaySample = ReadVisualDelayAsync(output, _visualDelayGeneration,
            _visualDelayEstimator.RouteId, refresh);
#endif
    }

#if ANDROID
    private async Task ReadVisualDelayAsync(PlatformAudioOutput output, long generation, int? routeId, bool refresh)
    {
        try
        {
            var reading = await Task.Run(() => output.ReadPresentationDelay(routeId, refresh));
            if (!IsCurrentVisualDelayRead(output, generation)) return;
            if (reading is { } sample)
            {
                _visualDelayEstimator.SetRoute(sample.Id);
                if (sample.Sampled)
                {
                    _lastVisualTimestampSample = Stopwatch.GetTimestamp();
                    _visualDelayEstimator.Observe(sample.Id, sample.Frame, sample.Stamp, sample.Residual);
                }
                _visualResidual = _visualDelayEstimator.Residual;
                _visualDelayDescription = sample.Route + (_visualResidual is int ms
                    ? $" · AudioTimestamp: остаточная оценка {ms} мс" +
                        (_visualDelayEstimator.IsStable ? "" : " (уточняется)")
                    : " · используется позиция аудиовыхода без остаточной оценки");
            }
            else
            {
                _visualDelayEstimator.Reset();
                _visualResidual = null;
                _visualDelayDescription = "AudioTrack: активный маршрут или оценка недоступны.";
            }
            ApplyVisualDelay();
        }
        catch (Exception failure)
        {
            if (!IsCurrentVisualDelayRead(output, generation)) return;
            _visualDelayEstimator.Reset();
            _visualResidual = null;
            _visualDelayDescription = "AudioTrack: оценка недоступна.";
            ApplyVisualDelay();
            RecordDiagnosticFailure("audio.visual-delay", failure);
        }
    }

    private bool IsCurrentVisualDelayRead(PlatformAudioOutput output, long generation) =>
        !_closed && _windowVisible && generation == _visualDelayGeneration &&
        ReferenceEquals(output, _visualDelayOutput);
#endif
}
