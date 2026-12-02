using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

/// <summary>Shows a detailed window and an overview of one deck with tap-to-seek on the overview.</summary>
public sealed partial class DeckView : Border
{
    private const double DragThreshold = 6;
    private const double MaxScrubSpeed = 30;
    private const double OverviewHeight = 44;
    private const double OverviewRevealSeconds = .42;
    private readonly Label _name = MixerStyle.RoleLabel("", MixerTextRole.ListTitle);
    private readonly Label _time = MixerStyle.RoleLabel("", MixerTextRole.Counter);
    private readonly Label _bpm = MixerStyle.RoleLabel("", MixerTextRole.Counter, MixerColor.Accent);
    // Temporary diagnostic controls; exporting reports lives in Settings.
    private readonly Button _markProblem = new()
    {
        Text = "⋯", FontFamily = "Inter", FontSize = 16, WidthRequest = 40,
        HeightRequest = 28, MinimumHeightRequest = 28, Padding = new Thickness(5, 0),
        CornerRadius = 6, VerticalOptions = LayoutOptions.Center, IsVisible = false
    };
    private readonly Button _markRhythm = new()
    {
        Text = "Ритм", FontFamily = "Inter", FontSize = 11, WidthRequest = 56,
        MinimumHeightRequest = 44, Padding = new Thickness(3, 0),
        CornerRadius = 6, VerticalOptions = LayoutOptions.Fill, IsVisible = false
    };
    private readonly Label _previewLabel = MixerStyle.Label("", MixerStyle.PhoneFont(12, 11));
    private readonly WaveformDrawable _detailDrawable = new() { Detailed = true };
    private readonly WaveformDrawable _overviewDrawable = new() { UseProgressBar = true };
    private readonly GraphicsView _detail;
    private readonly GraphicsView _overview;
    private readonly GraphicsView _detailCursor;
    private readonly GraphicsView _overviewCursor;
    private readonly Grid _overviewLayer;
#if !ANDROID && !WINDOWS
    private readonly Microsoft.Maui.Controls.Shapes.RectangleGeometry _overviewClip = new();
#endif
    private double _overviewProgress = 1;
    private double _overviewFrom = 1;
    private double _overviewTarget = 1;
    private double? _overviewStart;
    private bool _overviewAnimating;
    private long _detailStart = -1;
    private long _overviewPaintedPosition;
    private CachedTrack? _track;
    private readonly List<long> _manualTaps = [];
    private double _lastBeatPressTime = double.NegativeInfinity;
    private Guid _tapPassId;
    private long _lastTappedFrame;
    private bool _canTapBeats;
    private TrackBeatGrid? _adaptiveGrid;
    private int _adaptiveTapCount = -1;
    private long _position;
    private double _shownBpm = double.NaN;
    private TrackMusicalKey? _shownKey;
    private bool _shownUnknownKey;
    private long _displayPosition;
    private DeckPlayhead _playhead;
    private bool _animatePlayhead;
    private bool _snapPlayhead;
    private long _shownSecond = -1;
    private string _durationText = "";
    private bool _canSeek;
    private Deck _deck;

    public DeckView()
    {
        _detail = new PlaybackGraphicsView { Drawable = _detailDrawable, HeightRequest = 64 };
        _overview = new GraphicsView { Drawable = _overviewDrawable, HeightRequest = OverviewHeight };
        _detailCursor = new PlaybackGraphicsView { Drawable = _detailDrawable.CreateCursor(), InputTransparent = true };
        _overviewCursor = new PlaybackGraphicsView { Drawable = _overviewDrawable.CreateCursor(), InputTransparent = true };
        _overviewLayer = new Grid
        {
            HeightRequest = OverviewHeight, IsClippedToBounds = true, Children = { _overview, _overviewCursor }
        };
        _overviewLayer.SizeChanged += (_, _) => UpdateOverviewClip();
        SemanticProperties.SetDescription(_detail, "Детальная волна. Горизонтальный жест — перемотка, жест вверх — отмена.");
        SemanticProperties.SetDescription(_overview, "Полоса прогресса. Касание или перетаскивание — выбор позиции, жест вверх — отмена.");
        _previewLabel.HorizontalOptions = LayoutOptions.Center;
        _previewLabel.VerticalOptions = LayoutOptions.Center;
        _previewLabel.Padding = new Thickness(7, 3);
        MixerStyle.UseColor(_previewLabel, BackgroundColorProperty, MixerColor.Background);
        _previewLabel.InputTransparent = true;
        _previewLabel.IsVisible = false;

        foreach (var button in new[] { _markProblem, _markRhythm })
        {
            MixerStyle.UseColor(button, VisualElement.BackgroundColorProperty, MixerColor.Button);
            MixerStyle.UseColor(button, Button.TextColorProperty, MixerColor.Text);
        }
        SemanticProperties.SetDescription(_markProblem, "Действия деки");
        SemanticProperties.SetDescription(_markRhythm, "Нажимайте в такт басовым ударам для уточнения сетки");
        _markProblem.Clicked += async (_, _) =>
        {
            if (_track is not { } track) return;
            var choice = await PlayerView.ChooseDropdownAsync(_markProblem, "Действия деки",
                [new("report", "Добавить в отчёт"), new("auto", "Исходная сетка"),
                 new("adaptive", "Адаптивная сетка"), new("new-pass", "Начать новую разметку")]);
            if (!ReferenceEquals(track, _track)) return;
            if (choice == "new-pass") BeginNewTapPass();
            else if (choice == "report") ReportMarkRequested?.Invoke(track, _displayPosition, TrackMarkMode.Problem);
            else if (choice is "auto" or "adaptive")
                AdaptiveGridRequested?.Invoke(track, choice == "adaptive");
        };
        _markRhythm.Pressed += (_, _) => TapBeatNow();
        var header = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(new GridLength(40))],
            ColumnSpacing = 4
        };
        _bpm.LineBreakMode = LineBreakMode.TailTruncation;
        _name.VerticalTextAlignment = _time.VerticalTextAlignment = _bpm.VerticalTextAlignment = TextAlignment.Center;
        _bpm.IsVisible = false;
        header.Add(_name);
        header.Add(_bpm, 1);
        header.Add(_time, 2);
        header.Add(_markProblem, 3);
        header.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)];
        bool compactHeader = false;
        header.SizeChanged += (_, _) =>
        {
            bool next = header.Width > 0 && header.Width < 380;
            if (next == compactHeader) return;
            compactHeader = next;
            Grid.SetColumnSpan(_name, next ? 3 : 1);
            Grid.SetRow(_bpm, next ? 1 : 0);
            Grid.SetColumn(_bpm, next ? 0 : 1);
            Grid.SetRow(_time, next ? 1 : 0);
            Grid.SetColumn(_time, next ? 1 : 2);
        };
        var detailLayer = new Grid { Children = { _detail, _detailCursor, _previewLabel } };
        var waves = new VerticalStackLayout { Spacing = 5, Children = { detailLayer, _overviewLayer } };
        var waveformRow = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 5
        };
        waveformRow.Add(CreateFeedbackRail());
        waveformRow.Add(waves, 1);
        waveformRow.Add(_markRhythm, 2);
        MixerStyle.StyleCard(this, new VerticalStackLayout { Spacing = 5, Children = { header, waveformRow } });
        Padding = new Thickness(10, 7);

        TimelineInput.Attach(_detail, p => Begin(_detail, p), Move, End, CancelScrub);
        TimelineInput.Attach(_overview, p => Begin(_overview, p), Move, End, CancelScrub);
    }

    public event Action<CachedTrack, long>? SeekRequested;
    public event Action<CachedTrack, long, TrackMarkMode>? ReportMarkRequested;
    public event Action<CachedTrack, long, Guid>? BassBeatTapped;
    public event Action<CachedTrack, bool>? AdaptiveGridRequested;
    public event Action<CachedTrack>? DisplayedTrackChanged;

    public void SetAdaptiveGrid(CachedTrack track, TrackBeatGrid? grid, int tapCount, IReadOnlyList<long> activeMarkers)
    {
        if (!ReferenceEquals(track, _track) || tapCount < _adaptiveTapCount) return;
        _adaptiveTapCount = tapCount;
        _manualTaps.Clear();
        foreach (long marker in activeMarkers)
            if (marker >= 0 && marker <= track.Waveform.TotalFrames) _manualTaps.Add(marker);
        UpdateVisibleTapMarks();
        _adaptiveGrid = grid;
        _detailDrawable.AdaptiveRhythm = _overviewDrawable.AdaptiveRhythm = grid;
        InvalidateWaveGeometry();
    }

    private void ResetAdaptiveGrid()
    {
        BeginNewTapPass();
        _adaptiveTapCount = -1;
        _adaptiveGrid = _detailDrawable.AdaptiveRhythm = _overviewDrawable.AdaptiveRhythm = null;
    }

    private void BeginNewTapPass()
    {
        _tapPassId = Guid.Empty;
        _lastBeatPressTime = double.NegativeInfinity;
    }

    /// <summary>Manual timing is allowed only while the output is actually playing.</summary>
    public void SetBassTapEnabled(bool enabled)
    {
        if (!enabled && _canTapBeats) BeginNewTapPass();
        _canTapBeats = enabled;
        bool active = enabled && _track is not null;
        if (_markRhythm.IsEnabled != active) _markRhythm.IsEnabled = active;
    }

    private void TapBeatNow()
    {
        if (!_canTapBeats || _track is not { } track) return;
        double now = DeckPlayhead.Now;
        // Debounce accidental double contacts/key repeat, not musical subdivisions.
        if (now - _lastBeatPressTime < .075) return;
        long frame = _animatePlayhead
            ? _playhead.Advance(now, track.Waveform.TotalFrames)
            : _displayPosition;
        frame = Math.Clamp(frame, 0, track.Waveform.TotalFrames);
        double elapsed = now - _lastBeatPressTime;
        long distance = frame - _lastTappedFrame;
        if (_tapPassId == Guid.Empty || distance <= 0 || distance > 3.2 * PlaybackFormat.SampleRate ||
            elapsed > 5 || Math.Abs(distance / (double)PlaybackFormat.SampleRate - elapsed) > .6)
            _tapPassId = Guid.NewGuid();
        _lastBeatPressTime = now;
        _lastTappedFrame = frame;
        // Display the authoritative effective markers after the atomic save,
        // rather than briefly merging incompatible passes on screen.
        BassBeatTapped?.Invoke(track, frame, _tapPassId);
    }

    public void ClearBassTaps()
    {
        ResetAdaptiveGrid();
        _manualTaps.Clear();
        UpdateVisibleTapMarks();
    }

    private void UpdateVisibleTapMarks()
    {
        _manualTaps.Sort();
        long[] marks = [.. _manualTaps];
        _detailDrawable.ManualBeatFrames = _overviewDrawable.ManualBeatFrames = marks;
        _detail.Invalidate();
        _overview.Invalidate();
    }
    internal CachedTrack? DisplayedTrack => _track;
    internal bool IsOverviewAnimating => _overviewAnimating;
    internal bool IsOverviewCollapsed => !_overviewAnimating && _overviewProgress <= .00001;

    internal void SetPlayheadAnimation(bool enabled)
    {
        if (_animatePlayhead == enabled) return;
        _animatePlayhead = enabled;
        _snapPlayhead = true;
        if (!enabled && _displayPosition != _position)
        {
            _displayPosition = _position;
            Redraw();
        }
    }

    internal void SnapOnNextPosition()
    {
        _snapPlayhead = true;
        BeginNewTapPass();
    }

    /// <summary>Redraws the timeline from the visual position without updating the deck controls.</summary>
    internal void DrawPlayhead(double time)
    {
        if (!_animatePlayhead || _snapPlayhead || _track is not { } track) return;
        long position = _playhead.Advance(time, track.Waveform.TotalFrames);
        if (_displayPosition == position) return;
        _displayPosition = position;
        Redraw(forceOverview: false);
    }

    /// <summary>Keeps the last visible playhead while the deck leaves the screen.</summary>
    internal void FreezeForExit()
    {
        if (_track is null) return;
        SetBassTapEnabled(false);
        // Preserve the measured outgoing waveform until the containing slot
        // collapses. Do not abruptly hide the overview on a manual skip.
        _canSeek = false;
        _detail.InputTransparent = _overview.InputTransparent = true;
        CancelScrub();
        _overviewAnimating = false;
        _overviewStart = null;
        _overviewTarget = _overviewProgress;
    }

    /// <summary>Updates the playhead and gesture availability with the overview visible.</summary>
    internal void RefreshImportedMetadata()
    {
        if (_track is not null) _name.Text = _track.Title;
    }

    public void Show(PlayingTrack? playing, bool canSeek) => Show(playing, canSeek, showOverview: true);

    /// <summary>Updates the playhead and suppresses the overview and gestures during a mix.</summary>
    public void Show(PlayingTrack? playing, bool canSeek, bool showOverview, bool animateOverview = false)
    {
        if (playing is null && _track is null && !IsVisible) return;
        _canSeek = canSeek;
        _detail.InputTransparent = _overview.InputTransparent = !canSeek;
        bool revealOverview = _overviewProgress < 1 && showOverview;
        if (!_canSeek || !ReferenceEquals(_track, playing?.Track))
        {
            CancelScrub();
        }

        // A newly visible native view may draw immediately. Bind the new
        // waveform and its matching cursor before exposing the deck.
        if (!playing.HasValue) IsVisible = false;
        _markProblem.IsVisible = _markRhythm.IsVisible = playing.HasValue;
        bool active = playing.HasValue && _canTapBeats;
        if (_markRhythm.IsEnabled != active) _markRhythm.IsEnabled = active;
        if (playing is not { } deck)
        {
            SetOverview(false, animate: false);
            _track = null;
            ResetAdaptiveGrid();
            _manualTaps.Clear();
            _detailDrawable.ManualBeatFrames = _overviewDrawable.ManualBeatFrames = [];
            _detailDrawable.Waveform = _overviewDrawable.Waveform = null;
            return;
        }

        bool trackChanged = !ReferenceEquals(_track, deck.Track);
        if (trackChanged)
        {
#if ANDROID && LAVPULSE_PERF_TRACE
            using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Ui.DeckBind");
#endif
            _track = deck.Track;
            _position = _displayPosition = Math.Clamp(deck.Position, 0, Math.Max(0, deck.Track.Waveform.TotalFrames));
            _detailDrawable.Position = _overviewDrawable.Position = _displayPosition;
            _detailDrawable.Preview = _overviewDrawable.Preview = null;
            _overviewPaintedPosition = _displayPosition;
            ResetAdaptiveGrid();
            _manualTaps.Clear();
            _lastBeatPressTime = double.NegativeInfinity;
            _detailDrawable.ManualBeatFrames = _overviewDrawable.ManualBeatFrames = [];
            _shownSecond = -1;
            _durationText = FormatTime(deck.Track.Waveform.TotalFrames);
            _detailDrawable.Waveform = _overviewDrawable.Waveform = deck.Track.Waveform;
            InvalidateWaveGeometry();
            _name.Text = deck.Track.Title;
            SemanticProperties.SetDescription(_name, deck.Track.Title);
            _deck = deck.Deck;
            UpdateTitleColor();
        }

        // Resize the overview smoothly after a handoff without creating an independent timer.
        SetOverview(showOverview, animateOverview && !trackChanged);

        bool snap = trackChanged || _snapPlayhead || !_animatePlayhead;
        _snapPlayhead = false;
        _position = Math.Clamp(deck.Position, 0, Math.Max(0, deck.Track.Waveform.TotalFrames));
        double localBpm = (_adaptiveGrid ?? deck.Track.Waveform.Rhythm) is { HasBeatGrid: true } rhythm
            ? rhythm.DisplayBpmAt(_position) : 0;
        // The label displays whole BPM. A period interpolation within that
        // number does not need another string or native label update.
        localBpm = double.IsFinite(localBpm) && localBpm > 0
            ? Math.Round(localBpm, MidpointRounding.AwayFromZero) : 0;
        var localKey = deck.Track.Waveform.MusicalKey;
        bool localUnknown = false;
        if (deck.Track.Waveform.MusicProfile is { } profile && profile.TryGetLocalKey(_position, out var estimated))
        {
            localKey = estimated;
            localUnknown = estimated is null;
        }
        if (localBpm != _shownBpm || trackChanged || localKey != _shownKey || localUnknown != _shownUnknownKey)
        {
            _shownBpm = localBpm;
            _shownKey = localKey;
            _shownUnknownKey = localUnknown;
            string tempo = localBpm > 0 ? $"≈{localBpm:0}\u00a0BPM" : "";
            if (localKey is { IsValid: true } key)
                tempo += (tempo.Length == 0 ? "" : " · ") + $"{key.Name} / {key.Camelot}";
            if (localUnknown) tempo += (tempo.Length == 0 ? "" : " · ") + "Key ?";
            _bpm.Text = tempo;
            _bpm.IsVisible = tempo.Length != 0;
        }
        double time = DeckPlayhead.Now;
        _playhead.Observe(_position, deck.Speed, time, snap);
        long display = snap ? _position : _playhead.DisplayPosition;
        // The position timer supplies observations only while the display clock is
        // animating. Drawing both here and in DrawPlayhead violates the FPS limit.
        // Track changes, explicit seeks and paused positions still update immediately.
        if (trackChanged || snap || (!_animatePlayhead && (revealOverview || _displayPosition != display)))
        {
            _displayPosition = display;
            Redraw();
        }
        if (!IsVisible) IsVisible = true;
        if (trackChanged) DisplayedTrackChanged?.Invoke(deck.Track);
    }

    /// <summary>Reveals the fixed-height waveform using the shared display clock.</summary>
    internal void AdvanceOverview(double time)
    {
        if (!_overviewAnimating) return;
        _overviewStart ??= time;
        double progress = Math.Clamp((time - _overviewStart.Value) / OverviewRevealSeconds, 0, 1);
        SetOverviewProgress(_overviewFrom + (_overviewTarget - _overviewFrom) * PlayerMotion.Ease(progress));
        if (progress >= 1) _overviewAnimating = false;
    }

    internal void CancelOverviewAnimation()
    {
        _overviewAnimating = false;
        _overviewStart = null;
        SetOverviewProgress(_overviewTarget);
    }

    private void SetOverview(bool visible, bool animate)
    {
        double target = visible ? 1 : 0;
        if (!animate)
        {
            _overviewTarget = target;
            CancelOverviewAnimation();
            return;
        }
        if (target == _overviewTarget && (_overviewAnimating || _overviewProgress == target)) return;
        _overviewFrom = _overviewProgress;
        _overviewTarget = target;
        _overviewStart = null;
        _overviewAnimating = _overviewFrom != target;
        if (target > 0)
        {
            // Reserve the slot once, then reveal only its drawing.
            _overviewLayer.IsVisible = true;
            UpdateOverviewClip();
            _overview.Invalidate();
        }
    }

    private void SetOverviewProgress(double progress)
    {
        if (Math.Abs(_overviewProgress - progress) < .00001) return;
        _overviewProgress = progress;
        _overviewLayer.Opacity = progress;
        _overviewLayer.IsVisible = progress > 0;
        UpdateOverviewClip();
    }

    private void UpdateOverviewClip()
    {
#if ANDROID || WINDOWS
        // The native clipping path is not required for this fade. Keep
        // the fixed layout slot until the animation finishes and never mutate
        // a native outline during the incoming deck's layout pass.
        if (_overviewLayer.Clip is not null) _overviewLayer.Clip = null;
#else
        if (_overviewProgress >= 1 || !_overviewLayer.IsVisible)
        {
            if (_overviewLayer.Clip is not null) _overviewLayer.Clip = null;
            return;
        }
        if (!double.IsFinite(_overviewLayer.Width) || _overviewLayer.Width <= 0) return;
        _overviewClip.Rect = new Rect(0, 0, _overviewLayer.Width, OverviewHeight * _overviewProgress);
        if (!ReferenceEquals(_overviewLayer.Clip, _overviewClip)) _overviewLayer.Clip = _overviewClip;
#endif
    }

    /// <summary>Restyles both timelines while retaining position and seek gestures.</summary>
    internal void SetAppearance(PlayerSettings settings, MixerTheme theme)
    {
        bool progressBar = !settings.WaveformOverview;
        int detailSeconds = Math.Clamp(settings.WaveformDetailSeconds,
            PlayerSettings.MinimumWaveformDetailSeconds, PlayerSettings.MaximumWaveformDetailSeconds);
        bool themeChanged = !ReferenceEquals(_detailDrawable.Theme, theme);
        bool overviewChanged = _overviewDrawable.UseProgressBar != progressBar;
        var overviewMode = settings.WaveformOverviewBeatGrid ? DeckWaveformMode.BeatGrid : DeckWaveformMode.Color;
        bool modeChanged = _detailDrawable.Mode != settings.DetailedWaveform || _overviewDrawable.Mode != overviewMode;
        if (!themeChanged && !overviewChanged && !modeChanged && _detailDrawable.DetailWindowSeconds == detailSeconds) return;

        _detailDrawable.DetailWindowSeconds = _overviewDrawable.DetailWindowSeconds = detailSeconds;
        _detailDrawable.Mode = settings.DetailedWaveform;
        _overviewDrawable.Mode = overviewMode;
        if (themeChanged)
        {
            _detailDrawable.Colors = _overviewDrawable.Colors = theme.Visualization;
            _detailDrawable.Theme = _overviewDrawable.Theme = theme;
            UpdateTitleColor();
        }
        if (overviewChanged)
        {
            _overviewDrawable.UseProgressBar = progressBar;
            SemanticProperties.SetDescription(_overview, progressBar
                ? "Полоса прогресса. Касание или перетаскивание — выбор позиции, жест вверх — отмена."
                : "Обзорная волна. Касание или перетаскивание — выбор позиции, жест вверх — отмена.");
        }
        InvalidateWaveGeometry();
        Redraw();
    }

    private void UpdateTitleColor()
    {
        _name.RemoveDynamicResource(Label.TextColorProperty);
        _name.TextColor = _deck == Deck.A ? _detailDrawable.Theme[MixerColor.Accent] : _detailDrawable.Theme.AlternateForeground;
    }

    /// <summary>Draws both the real cursor and the pending seek with distinct markers.</summary>
    private void Redraw(bool forceOverview = true)
    {
        if (_track is null)
        {
            return;
        }
        long? preview = _gesture is not null && _moved ? (long)Math.Round(_preview) : null;
        _detailDrawable.Position = _overviewDrawable.Position = _displayPosition;
        _detailDrawable.Preview = _overviewDrawable.Preview = preview;
        long second = _displayPosition / PlaybackFormat.SampleRate;
        if (second != _shownSecond)
        {
            _shownSecond = second;
            _time.Text = $"{FormatTime(_displayPosition)} / {_durationText}";
        }
        _previewLabel.IsVisible = preview.HasValue;
        if (preview is long frame)
        {
            _previewLabel.Text = _gesture == _detail ? $"{FormatTime(frame)}   {_speed:+0;-0;0} с/с" : FormatTime(frame);
        }
        long start = _detailDrawable.WindowStart();
        if (start != _detailStart)
        {
            _detailStart = start;
            _detail.Invalidate();
        }
        _detailCursor.Invalidate();
        if (_overviewLayer.IsVisible && (forceOverview || _overviewDrawable.OverviewCursorMoved(
            _overviewPaintedPosition, _overview.Width)))
        {
            _overviewPaintedPosition = _displayPosition;
            _overviewCursor.Invalidate();
        }
    }

    private void InvalidateWaveGeometry()
    {
        _detailStart = -1;
        _detail.Invalidate();
        _overview.Invalidate();
    }

    private static string FormatTime(long frames)
    {
        long seconds = frames / PlaybackFormat.SampleRate;
        return $"{seconds / 60}:{seconds % 60:00}";
    }
}
