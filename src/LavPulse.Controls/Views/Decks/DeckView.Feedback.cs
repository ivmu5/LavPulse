using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class DeckView
{
    private readonly Button _like = MixerStyle.Button("", icon: "player_like.png");
    private readonly Button _dislike = MixerStyle.Button("", icon: "player_dislike.png");
    private bool _feedbackOpen;
    public event Action<CachedTrack, TrackBeatGrid?, TrackAnalysisFeedback>? AnalysisFeedbackRequested;

    private View CreateFeedbackRail()
    {
        var rail = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        Configure(_like, true); Configure(_dislike, false);
        rail.Add(_like); rail.Add(_dislike);
        return rail;

        void Configure(Button button, bool positive)
        {
            button.WidthRequest = 34; button.HeightRequest = 34; button.MinimumHeightRequest = 34;
            button.CornerRadius = 7;
            button.Padding = 0; button.FontSize = 16;
            SemanticProperties.SetDescription(button, positive
                ? "Хороший анализ. Удерживайте для выбора причины."
                : "Ошибка анализа. Удерживайте для выбора причины.");
            int press = 0;
            bool held = false;
            (CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At)? captured = null;
            button.Pressed += (_, _) =>
            {
                held = false;
                int generation = ++press;
                captured = Capture();
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(500), () =>
                {
                    if (generation != press || captured is null || _feedbackOpen) return;
                    held = true;
                    _ = OpenAsync(button, positive, captured.Value);
                });
            };
            button.Released += (_, _) => ++press;
            button.Clicked += (_, _) =>
            {
                if (held || _feedbackOpen) { held = false; captured = null; return; }
                var item = captured ?? Capture();
                captured = null;
                if (item is { } value && ReferenceEquals(value.Track, _track))
                    Publish(value, positive, "overall", null);
            };
            var secondary = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
            secondary.Tapped += async (_, _) =>
            {
                ++press; held = true; captured = null;
                if (Capture() is { } value) await OpenAsync(button, positive, value);
            };
            button.GestureRecognizers.Add(secondary);
        }
    }

    private (CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At)? Capture()
    {
        if (!IsVisible || Handler is null || _track is not { } track) return null;
        long frame = _animatePlayhead ? _playhead.Advance(DeckPlayhead.Now, track.Waveform.TotalFrames) : _displayPosition;
        return (track, _adaptiveGrid ?? track.Waveform.Rhythm, Math.Clamp(frame, 0, track.Waveform.TotalFrames),
            _adaptiveGrid is not null, DateTimeOffset.UtcNow);
    }

    private async Task OpenAsync(Button trigger, bool positive,
        (CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At) captured)
    {
        if (_feedbackOpen || PlayerView.FindPlayerFor(trigger) is not { } player ||
            !ReferenceEquals(captured.Track, _track)) return;
        _feedbackOpen = true;
        try
        {
            var menu = new AnalysisFeedbackMenu(positive);
            bool chosen = false;
            menu.Chosen += (reason, detail) =>
            {
                if (chosen) return;
                chosen = true;
                player.DismissTrackDetail();
                Publish(captured, positive, reason, detail);
            };
            await player.ShowTrackDetailAsync(menu, positive ? "Что определено хорошо?" : "Что определено неверно?",
                System.Threading.CancellationToken.None, 760, 550);
        }
        finally { _feedbackOpen = false; }
    }

    private void Publish((CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At) captured,
        bool positive, string reason, string? detail)
    {
        AnalysisFeedbackRequested?.Invoke(captured.Track, captured.Grid,
            new(positive, reason, detail, captured.Frame, captured.At, captured.Adaptive));
    }
}
