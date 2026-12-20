using Microsoft.Maui.Controls.Shapes;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerSettingsPanel
{
    private View CreateNotificationSection()
    {
        var position = Select("Расположение развёрнутых уведомлений",
            new (NotificationCorner Value, string Label)[]
            {
                (NotificationCorner.TopLeft, "Слева сверху"),
                (NotificationCorner.TopRight, "Справа сверху"),
                (NotificationCorner.BottomLeft, "Слева снизу"),
                (NotificationCorner.BottomRight, "Справа снизу")
            },
            _settings.NotificationPosition, NotificationPreview, value =>
            {
                _settings = _settings with { NotificationPosition = value };
                _previewAppearance?.Invoke(_settings);
            }, maxColumns: 2);
#if LAVPULSE_FIVE_ZONE_UI
        var hint = MixerStyle.Label("Обычные уведомления исчезают влево. Фоновые операции сворачиваются вправо; после завершения снова показывают результат и остаются справа до удаления. Нажмите значок, чтобы открыть подробности.", 12, MixerColor.Muted);
#else
        var hint = MixerStyle.Label("Стрелка сворачивает детали, боковая стрелка — всю карточку в значок. Фоновая операция продолжает работать; кольцо и процент показывают прогресс. Нажмите значок, чтобы развернуть карточку.", 12, MixerColor.Muted);
#endif
        var defaults = new PlayerSettings();
        var pinned = Number("Сворачивать фоновые операции через", "с",
            new(3, 60, defaults.PinnedNotificationSeconds, 1),
            _settings.PinnedNotificationSeconds,
            value => _settings = _settings with { PinnedNotificationSeconds = value });
        var transient = Number("Закрывать обычные уведомления через", "с",
            new(3, 60, defaults.TransientNotificationSeconds, 1),
            _settings.TransientNotificationSeconds,
            value => _settings = _settings with { TransientNotificationSeconds = value });
        return Section("Уведомления", position, pinned.Row, transient.Row, hint);
    }

    private static View NotificationPreview(NotificationCorner position)
    {
        bool right = position is NotificationCorner.TopRight or NotificationCorner.BottomRight;
        bool bottom = position is NotificationCorner.BottomLeft or NotificationCorner.BottomRight;
        var sample = new Grid { Padding = 5, HeightRequest = 48 };
        MixerStyle.UseColor(sample, BackgroundColorProperty, MixerColor.Surface);
        var card = new Border
        {
            WidthRequest = 34, HeightRequest = 17,
            HorizontalOptions = right ? LayoutOptions.End : LayoutOptions.Start,
            VerticalOptions = bottom ? LayoutOptions.End : LayoutOptions.Start,
            StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 4 },
            InputTransparent = true
        };
        MixerStyle.UseBrush(card, Border.StrokeProperty, MixerColor.Accent);
        MixerStyle.UseColor(card, BackgroundColorProperty, MixerColor.Card);
        sample.Add(card);
        return sample;
    }
}
