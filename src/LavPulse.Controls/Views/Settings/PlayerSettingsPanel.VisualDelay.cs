namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerSettingsPanel
{
    private WeakReference<Label>? _visualDelayStatus;
    private string _visualDelaySource = "Аудиовыход не определён.";

    public void UpdateVisualDelaySource(string description)
    {
        if (_visualDelaySource == description) return;
        _visualDelaySource = description;
        if (_visualDelayStatus?.TryGetTarget(out var status) == true)
            status.Text = description;
    }

    private View CreateVisualDelaySection()
    {
        var manual = Number("Ручная задержка", "мс", new(0, 1500, 0, 10),
            _settings.VisualDelayMilliseconds, value => _settings = _settings with { VisualDelayMilliseconds = value });
        var correction = Number("Поправка для Авто", "мс", new(-1500, 1500, 0, 10),
            _settings.VisualDelayCorrectionMilliseconds, value => _settings = _settings with { VisualDelayCorrectionMilliseconds = value });
        var mode = Select("Дополнительная компенсация",
            [(VisualDelayMode.Automatic, "Авто"), (VisualDelayMode.Manual, "Вручную"), (VisualDelayMode.Off, "Выкл.")],
            _settings.VisualDelayMode, null, value =>
            {
                _settings = _settings with { VisualDelayMode = value };
                manual.Row.IsVisible = value == VisualDelayMode.Manual;
                correction.Row.IsVisible = value == VisualDelayMode.Automatic;
            }, maxColumns: 3);
        manual.Row.IsVisible = _settings.VisualDelayMode == VisualDelayMode.Manual;
        correction.Row.IsVisible = _settings.VisualDelayMode == VisualDelayMode.Automatic;
        var source = MixerStyle.Label(_visualDelaySource, 12, MixerColor.Muted);
        _visualDelayStatus = new(source);
        return Section("Синхронизация со звуком", mode, manual.Row, correction.Row, source,
            MixerStyle.Label("Позиция аудиовыхода уже учитывается. Авто оценивает только оставшуюся задержку; без надёжной оценки используется позиция аудиовыхода без дополнительной задержки. Поправка применяется только в Авто. Во время воспроизведения компенсация изменяется плавно. Выкл. убирает дополнительную задержку, не меняя звук.", 11, MixerColor.Muted));
    }
}
