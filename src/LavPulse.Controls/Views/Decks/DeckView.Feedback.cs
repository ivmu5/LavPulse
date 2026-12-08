using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class DeckView
{
    private readonly Grid _like = new();
    private readonly Grid _dislike = new();
    private bool _feedbackOpen;
    private AnalysisFeedbackMenu? _activeFeedbackMenu;
    public event Action<CachedTrack, TrackBeatGrid?, TrackAnalysisFeedback>? AnalysisFeedbackRequested;

    private View CreateFeedbackRail()
    {
        var rail = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        Configure(_like, true); Configure(_dislike, false);
        rail.Add(_like); rail.Add(_dislike);
        return rail;

        void Configure(Grid button, bool positive)
        {
            button.WidthRequest = button.HeightRequest = 34;
            var icon = MixerStyle.IconButton(positive ? "player_like.png" : "player_dislike.png", 34);
            icon.CornerRadius = 7; icon.InputTransparent = true;
            button.Children.Add(icon);
            var input = new GraphicsView { Drawable = new TransparentInputDrawable() };
            button.Children.Add(input);
            SemanticProperties.SetDescription(input, positive
                ? "Хороший анализ. Удерживайте и перемещайте указатель для выбора причины."
                : "Ошибка анализа. Удерживайте и перемещайте указатель для выбора причины.");
            int press = 0;
            bool tracking = false, held = false, movedAway = false;
            PointF origin = default;
            AnalysisFeedbackMenu? gestureMenu = null;
            (CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At)? captured = null;

            TimelineInput.Attach(input, point =>
            {
                if (_feedbackOpen || PlayerView.FindPlayerFor(input) is not { CanStartFeedback: true } ||
                    Capture() is not { } value) return false;
                origin = point; captured = value; tracking = true; held = false; movedAway = false; gestureMenu = null;
                int generation = ++press;
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(500), () =>
                {
                    if (!tracking || generation != press || _feedbackOpen ||
                        captured is not { } item || !ReferenceEquals(item.Track, _track)) return;
                    held = true;
                    if (PlayerView.FindPlayerFor(input) is { CanStartFeedback: true } player)
                    {
                        gestureMenu = new AnalysisFeedbackMenu(positive, player.Theme);
                        _ = OpenAsync(input, positive, item, gestureMenu, held: true);
                    }
                });
                return true;
            }, point =>
            {
                if (!tracking) return;
                if (held && gestureMenu is { } menu)
                    PlayerView.FindPlayerFor(input)?.UpdateHeldFeedback(input, menu, point, commit: false);
                else if (Math.Abs(point.X - origin.X) > 12 || Math.Abs(point.Y - origin.Y) > 12)
                {
                    movedAway = true;
                    ++press; // Moving away before the threshold cancels a quick rating.
                }
            }, point =>
            {
                if (!tracking) return;
                tracking = false; ++press;
                if (held)
                {
                    if (gestureMenu is { } menu)
                        PlayerView.FindPlayerFor(input)?.UpdateHeldFeedback(input, menu, point, commit: true);
                }
                else if (!movedAway && PlayerView.FindPlayerFor(input) is { CanStartFeedback: true } &&
                    captured is { } item && ReferenceEquals(item.Track, _track) &&
                    Math.Abs(point.X - origin.X) <= 12 && Math.Abs(point.Y - origin.Y) <= 12 &&
                    point.X >= 0 && point.Y >= 0 && point.X <= input.Width && point.Y <= input.Height)
                    Publish(item, positive, "overall", null);
                captured = null; gestureMenu = null; held = false;
            }, () =>
            {
                tracking = false; ++press; captured = null;
                gestureMenu?.Cancel(); gestureMenu = null; held = false;
            });

#if !ANDROID
            var secondary = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
            secondary.Tapped += async (_, _) =>
            {
                if (_feedbackOpen || tracking || Capture() is not { } value ||
                    PlayerView.FindPlayerFor(input) is not { CanStartFeedback: true } player) return;
                await OpenAsync(input, positive, value, new AnalysisFeedbackMenu(positive, player.Theme), held: false);
            };
            input.GestureRecognizers.Add(secondary);
#endif
        }
    }

    private sealed class TransparentInputDrawable : IDrawable
    {
        public void Draw(ICanvas canvas, RectF dirtyRect) { }
    }

    private (CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At)? Capture()
    {
        if (!IsVisible || Handler is null || _track is not { } track) return null;
        long frame = _animatePlayhead ? _playhead.Advance(DeckPlayhead.Now, track.Waveform.TotalFrames) : _displayPosition;
        return (track, _adaptiveGrid ?? track.Waveform.Rhythm, Math.Clamp(frame, 0, track.Waveform.TotalFrames),
            _adaptiveGrid is not null, DateTimeOffset.UtcNow);
    }

    private async Task OpenAsync(View trigger, bool positive,
        (CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At) captured,
        AnalysisFeedbackMenu menu, bool held)
    {
        if (_feedbackOpen || PlayerView.FindPlayerFor(trigger) is not { CanStartFeedback: true } player ||
            !ReferenceEquals(captured.Track, _track))
        {
            menu.ReleaseGraphics();
            return;
        }
        _feedbackOpen = true;
        _activeFeedbackMenu = menu;
        var selection = new FeedbackOverlaySelection();
        void Cancel()
        {
            try { player.DismissFeedbackMenu(menu); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
        void Choose(string reason, string? detail)
        {
            try { selection.TryChoose(reason, detail, () => player.DismissFeedbackMenu(menu)); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
        try
        {
            menu.Canceled += Cancel;
            menu.Chosen += Choose;
            bool closed = await player.ShowFeedbackMenuAsync(trigger, menu,
                positive ? "Что определено хорошо?" : "Что определено неверно?", held);
            // Retain the captured track/frame, not whichever track is now
            // displayed by the deck. Never publish an unclosed or rejected choice.
            if (selection.Take(closed) is { } result)
                Publish(captured, positive, result.Reason, result.Detail);
        }
        catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        finally
        {
            menu.Canceled -= Cancel;
            menu.Chosen -= Choose;
            try { menu.ReleaseGraphics(); }
            finally
            {
                _activeFeedbackMenu = null;
                _feedbackOpen = false;
            }
        }
    }

    private void Publish((CachedTrack Track, TrackBeatGrid? Grid, long Frame, bool Adaptive, DateTimeOffset At) captured,
        bool positive, string reason, string? detail)
    {
        AnalysisFeedbackRequested?.Invoke(captured.Track, captured.Grid,
            new(positive, reason, detail, captured.Frame, captured.At, captured.Adaptive));
    }
}
