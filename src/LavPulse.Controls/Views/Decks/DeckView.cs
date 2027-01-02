using Laveyana.Audio.Playback;
using Microsoft.Maui.ApplicationModel;

namespace Laveyana.LavPulse.Controls;

/// <summary>Shows a detailed window and an overview of one deck with tap-to-seek on the overview.</summary>
public sealed partial class DeckView : Border
{
    private const double DragThreshold = 6;
    private const double MaxScrubSpeed = 30;
    private const double OverviewHeight = 44;
    private const double OverviewRevealSeconds = .42;
    private readonly Button _name = new()
    {
        FontFamily = "Inter", FontSize = MixerStyle.PhoneFont(13, 12), FontAttributes = FontAttributes.Bold,
        FontAutoScalingEnabled = true, LineBreakMode = LineBreakMode.TailTruncation,
        BackgroundColor = Colors.Transparent, Padding = 0, HorizontalOptions = LayoutOptions.Fill,
        MinimumHeightRequest = 34, VerticalOptions = LayoutOptions.Center
    };
    private readonly Label _time = MixerStyle.RoleLabel("", MixerTextRole.Counter);
    private readonly Label _bpm = MixerStyle.RoleLabel("", MixerTextRole.Counter, MixerColor.Accent);
    private readonly Button _markRhythm = new()
    {
        Text = "Ритм", FontFamily = "Inter", FontSize = 11, WidthRequest = 56,
        MinimumHeightRequest = 44, Padding = new Thickness(3, 0),
        CornerRadius = 6, VerticalOptions = LayoutOptions.Fill, IsVisible = false
    };
    private readonly Label _previewLabel = MixerStyle.Label("", MixerStyle.PhoneFont(12, 11));
    private readonly Label _mixStatusLabel = MixerStyle.Label("", 11, MixerColor.Muted);
    private IntelligentMixStatus? _shownMixStatus;
    private readonly WaveformDrawable _detailDrawable = new() { Detailed = true };
    private readonly WaveformDrawable _overviewDrawable = new() { UseProgressBar = true };
    private readonly GraphicsView _detail;
    private readonly GraphicsView _overview;
    private readonly GraphicsView _detailCursor;
    private readonly GraphicsView _overviewCursor;
    private readonly Grid _overviewLayer;
    private readonly View _feedbackRail;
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
    private TrackBeatGrid? _previewGrid;
    private TrackBeatGrid? _drawnRhythm;
    private bool _hasSavedAcceptedGrid;
    private int _shownGridKind = -1;
    private int _adaptiveTapCount = -1;
    private long _position;
    private double _shownBpm = double.NaN;
    private double _playbackRate = 1;
    private double _shownNativeBpm;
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
        _detailDrawable.DetailCache = new(() => MainThread.BeginInvokeOnMainThread(RefreshDetailWave));
        _detail.Loaded += (_, _) =>
        {
            RefreshDetailSource();
            RefreshDetailWave();
        };
        _detail.Unloaded += (_, _) => _detailDrawable.DetailCache.SetTrack(null);
        _overview = new GraphicsView { Drawable = _overviewDrawable, HeightRequest = OverviewHeight };
        _detailCursor = new PlaybackGraphicsView { Drawable = _detailDrawable.CreateCursor(), InputTransparent = true };
        _overviewCursor = new PlaybackGraphicsView { Drawable = _overviewDrawable.CreateCursor(), InputTransparent = true };
        _overviewLayer = new Grid
        {
            HeightRequest = OverviewHeight, IsClippedToBounds = true, ZIndex = 1,
            AnchorY = 0, Children = { _overview, _overviewCursor }
        };
        MixerStyle.UseColor(_overviewLayer, BackgroundColorProperty, MixerColor.Card);
        SemanticProperties.SetDescription(_detail, "Детальная волна. Горизонтальный жест — перемотка, жест вверх — отмена.");
        SemanticProperties.SetDescription(_overview, "Полоса прогресса. Касание или перетаскивание — выбор позиции, жест вверх — отмена.");
        _previewLabel.HorizontalOptions = LayoutOptions.Center;
        _previewLabel.VerticalOptions = LayoutOptions.Center;
        _previewLabel.Padding = new Thickness(7, 3);
        MixerStyle.UseColor(_previewLabel, BackgroundColorProperty, MixerColor.Background);
        _previewLabel.InputTransparent = true;
        _previewLabel.IsVisible = false;

        MixerStyle.UseColor(_markRhythm, BackgroundColorProperty, MixerColor.Button);
        MixerStyle.UseColor(_markRhythm, Button.TextColorProperty, MixerColor.Text);
        SemanticProperties.SetHint(_name, "Открывает действия деки");
        SemanticProperties.SetDescription(_markRhythm, "Нажимайте в такт басовым ударам для уточнения сетки");
        _name.Clicked += async (_, _) => await OpenDeckActionsAsync();
        TokenContextGesture.Attach(_name, OpenDeckActionsAsync);
        async Task OpenDeckActionsAsync()
        {
            if (_track is not { } track) return;
            // Capture the exact proposal at menu open. A late recalculation
            // is not implicitly accepted by the gesture.
            var preview = _previewGrid;
            var options = new List<ActionMenuOption>
            {
                new("report", "Добавить в отчёт"),
                new("auto", track.AcceptedRhythm is null ? "Рабочая сетка (исходная)" : "Рабочая сетка (принята)",
                    Selected: preview is null),
                new("adaptive", "Предпросмотр адаптивной сетки", Selected: preview is not null),
                new("new-pass", "Начать новую разметку")
            };
            if (preview is not null)
                options.Add(new("accept", "Принять показанную сетку"));
            if (track.AcceptedRhythm is not null || _hasSavedAcceptedGrid)
                options.Add(new("reset", track.AcceptedRhythm is not null
                    ? "Отменить принятую сетку" : "Удалить устаревшую принятую сетку"));
            var choice = await PlayerView.ChooseDropdownAsync(_name, "Действия деки", options);
            if (!ReferenceEquals(track, _track)) return;
            if (choice == "new-pass") BeginNewTapPass();
            else if (choice == "report") ReportMarkRequested?.Invoke(track, _displayPosition, TrackMarkMode.Problem);
            else if (choice is "auto" or "adaptive")
                AdaptiveGridRequested?.Invoke(track, choice == "adaptive");
            else if (choice == "accept" && preview is not null)
                AcceptedGridRequested?.Invoke(track, preview);
            else if (choice == "reset")
                AcceptedGridRequested?.Invoke(track, null);
        }
        _markRhythm.Pressed += (_, _) => TapBeatNow();
        var header = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = 4
        };
        _bpm.LineBreakMode = LineBreakMode.TailTruncation;
        _time.VerticalTextAlignment = _bpm.VerticalTextAlignment = TextAlignment.Center;
        _bpm.IsVisible = false;
        header.Add(_name);
        header.Add(_bpm, 1);
        header.Add(_time, 2);
        header.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)];
        bool compactHeader = false;
        header.SizeChanged += (_, _) =>
        {
            bool next = header.Width > 0 && header.Width < 380;
            if (next == compactHeader) return;
            compactHeader = next;
            // In compact mode both counters have bounded widths. An Auto
            // column for a long time/key string must not starve the title.
            header.ColumnDefinitions[1].Width = next ? new GridLength(0) : GridLength.Auto;
            header.ColumnDefinitions[2].Width = next ? GridLength.Star : GridLength.Auto;
            Grid.SetColumnSpan(_name, next ? 3 : 1);
            Grid.SetRow(_bpm, next ? 1 : 0);
            Grid.SetColumn(_bpm, next ? 0 : 1);
            Grid.SetColumnSpan(_bpm, next ? 2 : 1);
            Grid.SetRow(_time, next ? 1 : 0);
            _time.LineBreakMode = next ? LineBreakMode.WordWrap : LineBreakMode.NoWrap;
            _time.MaxLines = next ? 2 : 1;
            _time.HorizontalTextAlignment = TextAlignment.End;
        };
        var detailLayer = new Grid { Children = { _detail, _detailCursor, _previewLabel } };
        var waveformRow = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            RowDefinitions = [new(GridLength.Auto), new(new GridLength(OverviewHeight))], ColumnSpacing = 5, RowSpacing = 5
        };
        _feedbackRail = CreateFeedbackRail();
        waveformRow.Add(_feedbackRail);
        waveformRow.Add(detailLayer, 1);
        waveformRow.Add(_markRhythm, 2);
        waveformRow.Add(_overviewLayer, row: 1);
        Grid.SetColumnSpan(_overviewLayer, 3);
        _mixStatusLabel.IsVisible = false;
        _mixStatusLabel.LineBreakMode = LineBreakMode.WordWrap;
        MixerStyle.StyleCard(this, new VerticalStackLayout { Spacing = 5, Children = { header, waveformRow, _mixStatusLabel } });
        Padding = new Thickness(10, 7);

        TimelineInput.Attach(_detail, p => Begin(_detail, p), Move, End, CancelScrub);
        TimelineInput.Attach(_overview, p => Begin(_overview, p), Move, End, CancelScrub);
    }

    public event Action<CachedTrack, long>? SeekRequested;
    public event Action<CachedTrack, long, TrackMarkMode>? ReportMarkRequested;
    public event Action<CachedTrack, long, Guid>? BassBeatTapped;
    public event Action<CachedTrack, bool>? AdaptiveGridRequested;
    /// <summary>Explicitly accept this exact preview, or reset the accepted grid with null.</summary>
    public event Action<CachedTrack, TrackBeatGrid?>? AcceptedGridRequested;
    public event Action<CachedTrack>? DisplayedTrackChanged;

    public void SetAdaptiveGrid(CachedTrack track, TrackBeatGrid? grid, int tapCount, IReadOnlyList<long> activeMarkers) =>
        SetAdaptiveGridState(track, grid, tapCount, activeMarkers, track.AcceptedRhythm is not null);

    public void SetAdaptiveGridState(CachedTrack track, TrackBeatGrid? grid, int tapCount,
        IReadOnlyList<long> activeMarkers, bool hasSavedAcceptedGrid)
    {
        if (!ReferenceEquals(track, _track) || tapCount < _adaptiveTapCount) return;
        _adaptiveTapCount = tapCount;
        _hasSavedAcceptedGrid = hasSavedAcceptedGrid;
        _manualTaps.Clear();
        foreach (long marker in activeMarkers)
            if (marker >= 0 && marker <= track.Waveform.TotalFrames) _manualTaps.Add(marker);
        UpdateVisibleTapMarks();
        _previewGrid = grid;
        RefreshDisplayRhythm(track);
        UpdateTempoLabel(track, _position);
    }

    private void RefreshDisplayRhythm(CachedTrack track)
    {
        var grid = _previewGrid ?? track.AcceptedRhythm;
        if (ReferenceEquals(grid, _drawnRhythm)) return;
        _drawnRhythm = _detailDrawable.AdaptiveRhythm = _overviewDrawable.AdaptiveRhythm = grid;
        InvalidateWaveGeometry();
    }

    private void UpdateTempoLabel(CachedTrack track, long position, bool force = false)
    {
        double localBpm = (_drawnRhythm ?? track.Waveform.Rhythm) is { HasBeatGrid: true } rhythm
            ? rhythm.DisplayBpmAt(position) : 0;
        // Show the actual audible tempo during incoming adaptation/release.
        // Round both values before comparing them to avoid per-frame strings.
        double nativeBpm = double.IsFinite(localBpm) && localBpm > 0
            ? Math.Round(localBpm, MidpointRounding.AwayFromZero) : 0;
        bool adapted = nativeBpm > 0 && double.IsFinite(_playbackRate) && Math.Abs(_playbackRate - 1) > .005;
        localBpm = adapted ? Math.Round(localBpm * _playbackRate, MidpointRounding.AwayFromZero) : nativeBpm;
        double shownNative = adapted ? nativeBpm : 0;
        var localKey = track.Waveform.MusicalKey;
        bool localUnknown = false;
        if (track.Waveform.MusicProfile is { } profile && profile.TryGetLocalKey(position, out var estimated))
        {
            localKey = estimated;
            localUnknown = estimated is null;
        }
        int kind = _previewGrid is not null ? 2 : _drawnRhythm is not null ? 1 : 0;
        if (localBpm != _shownBpm || shownNative != _shownNativeBpm || force || kind != _shownGridKind ||
            localKey != _shownKey || localUnknown != _shownUnknownKey)
        {
            _shownBpm = localBpm;
            _shownNativeBpm = shownNative;
            _shownGridKind = kind;
            _shownKey = localKey;
            _shownUnknownKey = localUnknown;
            string tempo = localBpm > 0 ? $"≈{localBpm:0}\u00a0BPM" : "";
            if (shownNative > 0) tempo += $" · исход. {shownNative:0}";
            if (localKey is { IsValid: true } key)
                tempo += (tempo.Length == 0 ? "" : " · ") + $"{key.Name} / {key.Camelot}";
            if (localUnknown) tempo += (tempo.Length == 0 ? "" : " · ") + "Key ?";
            if (kind != 0)
                tempo += (tempo.Length == 0 ? "" : " · ") + (kind == 2 ? "Предпросм." : "Принята");
            _bpm.Text = tempo;
            _bpm.IsVisible = tempo.Length != 0;
        }
    }

    private void ResetAdaptiveGrid()
    {
        BeginNewTapPass();
        _adaptiveTapCount = -1;
        _hasSavedAcceptedGrid = false;
        _previewGrid = _drawnRhythm = _detailDrawable.AdaptiveRhythm = _overviewDrawable.AdaptiveRhythm = null;
        _shownGridKind = -1;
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

    public void TapBassBeat() => TapBeatNow();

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
        if (_track is { } track)
        {
            RefreshDisplayRhythm(track);
            UpdateTempoLabel(track, _position);
        }
        InvalidateWaveGeometry();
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

    /// <summary>Shows only the preview belonging to the currently bound outgoing track.</summary>
    public void SetMixPreview(IntelligentAutoMixPreview? preview)
    {
        if (preview is not null && !ReferenceEquals(_track, preview.Outgoing)) preview = null;
        if (ReferenceEquals(_detailDrawable.MixPreview, preview)) return;
        _detailDrawable.MixPreview = _overviewDrawable.MixPreview = preview;
        // The overlay does not invalidate the cached waveform geometry.
        _detail.Invalidate();
        _overview.Invalidate();
    }
    /// <summary>Explains the current advisory result without re-running the planner.</summary>
    public void SetMixStatus(IntelligentMixStatus? status)
    {
        if (_track is null) status = null;
        if (_shownMixStatus == status) return;
        _shownMixStatus = status;
        _mixStatusLabel.IsVisible = status.HasValue;
        if (status is not { } value) { _mixStatusLabel.Text = ""; return; }
        string message = value.Availability switch
        {
            IntelligentMixAvailability.ManualOnly => "сведение при переключении",
            IntelligentMixAvailability.Disabled => "интеллектуальный автомикс выключен",
            IntelligentMixAvailability.Suspended => "приостановлен (повтор или переход)",
            IntelligentMixAvailability.NoSuccessor => "ожидается следующий трек",
            IntelligentMixAvailability.Preparing => "подготовка сведения…",
            IntelligentMixAvailability.AudioUnavailable => "подготовка звука недоступна",
            _ => value.Reason switch
            {
                IntelligentAutoMixStartReason.Aligned => value.OutgoingStride != value.IncomingStride
                    ? $"готово · ритм {value.OutgoingStride}:{value.IncomingStride} · темп {value.IncomingRate:P0}"
                    : value.IncomingRate != 1 ? $"готово · темп {value.IncomingRate:P0}" : "готово",
                IntelligentAutoMixStartReason.UnsupportedOverlap => "слишком короткий переход",
                IntelligentAutoMixStartReason.MissingOrInvalidGrid => "нет достоверной сетки",
                IntelligentAutoMixStartReason.DistantIntro => "длительное вступление",
                IntelligentAutoMixStartReason.NoBoundedAnchor => "нет подходящей точки",
                IntelligentAutoMixStartReason.InsufficientPairs => "мало совпадающих ударов",
                IntelligentAutoMixStartReason.WeakLocalRhythm => "слабая локальная ритмика",
                IntelligentAutoMixStartReason.IncompatibleTempo => "несовместимый темп",
                IntelligentAutoMixStartReason.UnmeteredBoundary => "неритмичный участок",
                IntelligentAutoMixStartReason.PhaseMismatch => "удары не совпадают",
                IntelligentAutoMixStartReason.HarmonyClash => "конфликт тональностей",
                IntelligentAutoMixStartReason.SpeedChanged => "темп текущей деки изменён",
                IntelligentAutoMixStartReason.RhythmChanged => "сетка изменилась",
                IntelligentAutoMixStartReason.MissedBoundary => "точка перехода уже пройдена",
                _ => "нет подготовленного плана"
            }
        };
        _mixStatusLabel.Text = "Сведение: " + message;
    }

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
        _activeFeedbackMenu?.Cancel();
        SetMixPreview(null);
        SetMixStatus(null);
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
        if (_track is not null) SetTrackTitle(_track.Title);
    }

    private void SetTrackTitle(string title)
    {
        if (_name.Text != title) _name.Text = title;
        SemanticProperties.SetDescription(_name, title);
        ToolTipProperties.SetText(_name, title);
    }

    public void Show(PlayingTrack? playing, bool canSeek) => Show(playing, canSeek, showOverview: true);

    /// <summary>Updates the playhead and suppresses the overview and gestures during a mix.</summary>
    public void Show(PlayingTrack? playing, bool canSeek, bool showOverview, bool animateOverview = false)
    {
        if (playing is null && _track is null && !IsVisible) return;
        _canSeek = canSeek;
        _detail.InputTransparent = _overview.InputTransparent = !canSeek;
        bool revealOverview = _overviewProgress < 1 && showOverview;
        if (!ReferenceEquals(_track, playing?.Track)) _activeFeedbackMenu?.Cancel();
        if (!_canSeek || !ReferenceEquals(_track, playing?.Track))
        {
            CancelScrub();
        }

        // A newly visible native view may draw immediately. Bind the new
        // waveform and its matching cursor before exposing the deck.
        if (!playing.HasValue) IsVisible = false;
        _markRhythm.IsVisible = playing.HasValue;
        bool active = playing.HasValue && _canTapBeats;
        if (_markRhythm.IsEnabled != active) _markRhythm.IsEnabled = active;
        if (playing is not { } deck)
        {
            SetOverview(false, animate: false);
            SetMixPreview(null);
            SetMixStatus(null);
            _track = null;
            _playbackRate = 1;
            RefreshDetailSource();
            ResetAdaptiveGrid();
            _manualTaps.Clear();
            _detailDrawable.ManualBeatFrames = _overviewDrawable.ManualBeatFrames = [];
            _detailDrawable.Waveform = _overviewDrawable.Waveform = null;
            SetTrackTitle("");
            _bpm.Text = _time.Text = "";
            _bpm.IsVisible = false;
            return;
        }

        bool trackChanged = !ReferenceEquals(_track, deck.Track);
        if (trackChanged)
        {
            SetMixPreview(null);
            SetMixStatus(null);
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
            RefreshDetailSource();
            InvalidateWaveGeometry();
            SetTrackTitle(deck.Track.Title);
            _deck = deck.Deck;
            UpdateTitleColor();
        }

        // Resize the overview smoothly after a handoff without creating an independent timer.
        SetOverview(showOverview, animateOverview && !trackChanged);

        bool snap = trackChanged || _snapPlayhead || !_animatePlayhead;
        _snapPlayhead = false;
        _position = Math.Clamp(deck.Position, 0, Math.Max(0, deck.Track.Waveform.TotalFrames));
        RefreshDisplayRhythm(deck.Track);
        _playbackRate = deck.Speed;
        UpdateTempoLabel(deck.Track, _position, trackChanged);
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
            // The slot stays measured. Refresh the drawing when it becomes visible.
            _overview.Invalidate();
        }
    }

    private void SetOverviewProgress(double progress)
    {
        if (Math.Abs(_overviewProgress - progress) < .00001) return;
        _overviewProgress = progress;
        var (wave, controls) = PlayerMotion.DeckOverview(progress);
        _overviewLayer.Opacity = wave;
        _overviewLayer.ScaleY = .7 + .3 * wave;
        // Keep the overview in its measured slot throughout both phases.
        _overviewLayer.InputTransparent = wave < 1;
        _feedbackRail.TranslationY = _markRhythm.TranslationY = (1 - controls) * (OverviewHeight + 5);
        _feedbackRail.Opacity = _markRhythm.Opacity = controls;
        _feedbackRail.InputTransparent = _markRhythm.InputTransparent = controls < 1;
    }

    /// <summary>Restyles both timelines while retaining position and seek gestures.</summary>
    internal void SetAppearance(PlayerSettings settings, MixerTheme theme)
    {
        bool progressBar = !settings.WaveformOverview;
        int detailSeconds = settings.WaveformDetailSeconds;
        bool themeChanged = !ReferenceEquals(_detailDrawable.Theme, theme);
        bool overviewChanged = _overviewDrawable.UseProgressBar != progressBar;
        var overviewMode = settings.WaveformOverviewBeatGrid ? DeckWaveformMode.BeatGrid : DeckWaveformMode.Color;
        bool modeChanged = _detailDrawable.Mode != settings.DetailedWaveform || _overviewDrawable.Mode != overviewMode;
        bool windowChanged = _detailDrawable.DetailWindowSeconds != detailSeconds;
        if (!themeChanged && !overviewChanged && !modeChanged && !windowChanged) return;

        if (windowChanged)
        {
            _detailDrawable.DetailWindowSeconds = _overviewDrawable.DetailWindowSeconds = detailSeconds;
            RefreshDetailSource();
        }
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
        if (themeChanged || overviewChanged || modeChanged) InvalidateWaveGeometry();
        else _detailStart = -1;
        Redraw();
    }

    private void RefreshDetailSource()
    {
        bool useFine = _detail.IsLoaded && _detailDrawable.DetailWindowSeconds <= WaveformDetailCache.MaximumWindowSeconds;
        _detailDrawable.DetailCache!.SetTrack(useFine ? _track : null);
    }

    private void RefreshDetailWave()
    {
        if (_detail.IsLoaded && _track is not null) _detail.Invalidate();
    }

    private void UpdateTitleColor()
    {
        _name.RemoveDynamicResource(Button.TextColorProperty);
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




