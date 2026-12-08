using System.Diagnostics;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.AudioOutput;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private PlatformAudioOutput? _visualDelayOutput;
    private Task _visualDelaySample = Task.CompletedTask;
    private int? _visualResidual;
    private int _appliedVisualDelay = -1;
    private string _visualDelayDescription = "Аудиовыход не определён.";
#if ANDROID
    private long _lastVisualDelaySample;
    private (int Id, long Frame, long Stamp)? _previousVisualTimestamp;
#endif

    private void SetVisualDelayOutput(PlatformAudioOutput? output)
    {
        _visualDelayOutput = output;
        _visualResidual = null;
#if ANDROID
        _lastVisualDelaySample = 0;
        _previousVisualTimestamp = null;
#endif
        _visualDelayDescription = output is null ? "Аудиовыход не активен." :
#if ANDROID
            "AudioTrack: определение маршрута…";
#else
            "Позиция аудиовыхода учитывается; остаточная задержка и активный маршрут не определены.";
#endif
        ApplyVisualDelay();
    }

    private void ApplyVisualDelay()
    {
        int delay = VisualDelayPolicy.Resolve(_settings.VisualDelayMode, _settings.VisualDelayMilliseconds,
            _settings.VisualDelayCorrectionMilliseconds, _visualResidual);
        if (delay != _appliedVisualDelay)
        {
            _playback.SetVisualDelay(delay);
            _appliedVisualDelay = delay;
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
        _visualDelaySample = ReadVisualDelayAsync(output);
#endif
    }

#if ANDROID
    private async Task ReadVisualDelayAsync(PlatformAudioOutput output)
    {
        try
        {
            var reading = await Task.Run(output.ReadPresentationDelay);
            if (_closed || !_windowVisible || !ReferenceEquals(output, _visualDelayOutput)) return;
            _visualResidual = null;
            if (reading is { } sample)
            {
                // A new route needs advancing timestamps before its estimate is
                // eligible. Missing or stalled samples restore the manual fallback.
                if (_previousVisualTimestamp is { } previous && previous.Id == sample.Id &&
                    sample.Frame > previous.Frame && sample.Stamp > previous.Stamp)
                    _visualResidual = sample.Residual;
                _previousVisualTimestamp = (sample.Id, sample.Frame, sample.Stamp);
                _visualDelayDescription = sample.Route + (_visualResidual is int ms
                    ? $" · AudioTimestamp: остаточная оценка {ms} мс"
                    : " · остаточная задержка неизвестна");
            }
            else
            {
                _previousVisualTimestamp = null;
                _visualDelayDescription = "AudioTrack: активный маршрут или оценка недоступны.";
            }
            ApplyVisualDelay();
        }
        catch (Exception failure)
        {
            if (_closed || !_windowVisible || !ReferenceEquals(output, _visualDelayOutput)) return;
            _previousVisualTimestamp = null;
            _visualResidual = null;
            _visualDelayDescription = "AudioTrack: оценка недоступна.";
            ApplyVisualDelay();
            RecordDiagnosticFailure("audio.visual-delay", failure);
        }
    }
#endif
}
