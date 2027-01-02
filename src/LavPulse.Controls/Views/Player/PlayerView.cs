using System.Threading;
using Laveyana.Audio.Playback;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls.Shapes;

namespace Laveyana.LavPulse.Controls;

/// <summary>Composes the native player, decks, master spectrum and track feed.</summary>
public sealed partial class PlayerView : Grid
{
    private bool _syncingEqualizerToggle;
    private const string PlayIcon = "player_play.png";
    private const string PauseIcon = "player_pause.png";
    private readonly ImageButton _play = MixerStyle.IconButton(PlayIcon, 56, primary: true);
    private readonly ImageButton _previous = MixerStyle.IconButton("player_previous.png", 44);
    private readonly ImageButton _next = MixerStyle.IconButton("player_next.png", 44);
    private readonly Label _masterTempoLabel = MixerStyle.Label("", 12, MixerColor.Accent);
    private (double? Effective, double? Target, bool PitchPreserved)? _shownMasterTempo;
    private readonly Button _automix = MixerStyle.Button("Автомикс", icon: "player_automix.png", stacked: true);
#if WINDOWS
    private readonly Button _djToggle = MixerStyle.Button("DJ", stacked: true);
#endif
    private View? _djWorkspace = null;
    private readonly ImageButton _repeatOne = MixerStyle.IconButton("player_repeat_one.png", 44);
    private readonly ImageButton _equalizer = MixerStyle.IconButton("player_equalizer.png", 44);
    private readonly Switch _equalizerToggle = new()
    {
        WidthRequest = 48,
        VerticalOptions = LayoutOptions.Center
    };
    private readonly Border _equalizerGroup = new()
    {
        StrokeThickness = 0,
        HeightRequest = 44,
        VerticalOptions = LayoutOptions.Center,
        StrokeShape = new RoundRectangle { CornerRadius = 9 }
    };
    private readonly Button _settings = MixerStyle.Button("Настройки", icon: "player_settings.png", stacked: true);
    private readonly TrackQueueView _queue = new();
    private readonly PlayerWorkspaceView _workspace;
    private readonly Grid _body = new() { IsClippedToBounds = true };
    private readonly ContentView _panelHost = new() { IsClippedToBounds = true, IsVisible = false };
    private readonly Grid _decks = new() { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)] };
    private bool? _playIconPlaying;
    private bool? _autoMixAppearance;
    private bool? _repeatAppearance;
    private bool? _equalizerAppearance;
    private CancellationTokenSource? _previousHold;
    private bool _previousWasHeld;
    private const int PreviousHoldMilliseconds = 550;

    public void StartFrameMeasurement() => Spectrum.StartMeasurement();
    public void StopFrameMeasurement() => Spectrum.StopMeasurement();
    public (long Ticks, long Updates, long Invalidations) FrameMeasurement => Spectrum.Measurement;
    public (long Calls, long Ticks, long MaxTicks) SpectrumDrawMeasurement => Spectrum.DrawMeasurement;
    public (UiFrameTiming Callbacks, UiFrameTiming Updates) FrameTimingMeasurement => Spectrum.TimingMeasurement;
    public bool CollectWorkspaceMetrics { get => _workspace.CollectMetrics; set => _workspace.CollectMetrics = value; }

    public PlayerView()
    {
        MixerStyle.ApplyTheme(Resources, Theme, refreshIcons: true);
        BackgroundColor = Theme[MixerColor.Background];
        MixerStyle.StyleSwitch(_equalizerToggle);
        MixerStyle.UseColor(_equalizerGroup, BackgroundColorProperty, MixerColor.Button);
        IsClippedToBounds = true;
        this.Add(Spectrum);
        _automix.FontSize = _settings.FontSize = MixerStyle.PhoneFont(12, 10.5);
        _decks.Add(CurrentDeck);
        _decks.Add(IncomingDeck, row: 1);
        var player = CreatePlayerLayout();
        _body.Add(player);
        _workspace = new PlayerWorkspaceView(new Grid
        {
            IsClippedToBounds = true,
            Children = { _body, _panelHost, _informationHost }
        }, () => !IsInformationPageOpen && (_queue.IsEditing || _panelHost.Content is TrackLibraryPanel or PlayerSettingsPanel ||
            (_djWorkspace is not null && _panelHost.Content is null)));
        this.Add(_workspace);
#if LAVPULSE_OWNED_WORKSPACE
        SectionTitleChanged += () => _workspace.RefreshGeometry(Panel ?? (_queue.IsEditing ? _queue : null));
#else
        SectionTitleChanged += _workspace.RefreshGeometry;
#endif

        _queue.SetMasterSpectrum(Spectrum.QueueDrawable);
        _queue.AnimationChanged += active =>
        {
            _queueAnimating = active;
            SyncUiFrames();
        };
        CurrentDeck.ScrubAnimationChanged += SyncUiFrames;
        IncomingDeck.ScrubAnimationChanged += SyncUiFrames;
        Spectrum.VisualizationChanged += () =>
        {
            if (Panel is null) _queue.InvalidateMasterSpectrum();
        };
        _queue.LibraryRequested += () => LibraryRequested?.Invoke();
        this.Add(_overlayBackdrop);
        this.Add(_trackDetailHost);
        InitializeNotifications();
        Unloaded += (_, _) =>
        {
            CloseTrackDetail();
            TryDismissActionOverlay();
#if LAVPULSE_OWNED_WORKSPACE
            // The coordinator may still be applying or restoring a page.
            // CloseCoreAsync retires managed pages after joining navigation.
            if (ManagedInformationOpenRequested is null)
#endif
                while (TryCloseInformationPage()) { }
            TryDismissActionOverlay();
        };

        _queue.ShowCurrent(null);
        CurrentDeck.Show(null, false);
        IncomingDeck.Show(null, false);
    }

    /// <summary>Keeps playback controls at the bottom and gives the waves room to scroll in short windows.</summary>
    private View CreatePlayerLayout()
    {
        var deckScroll = new ScrollView
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Never,
            Content = _decks
        };
        var player = new Grid
        {
            RowSpacing = 8,
            RowDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)]
        };
        player.Add(_queue);
        player.Add(deckScroll, row: 1);
        _masterTempoLabel.HorizontalTextAlignment = TextAlignment.Center;
        _masterTempoLabel.IsVisible = false;
        var transport = new VerticalStackLayout { Spacing = 5, Children = { Status, _masterTempoLabel, CreateTransport() } };
        player.Add(transport, row: 2);
        bool split = false;
        void UpdatePlayerLayout()
        {
            if (!_body.IsVisible || _body.Width <= 0 || _body.Height <= 0) return;
#if ANDROID && LAVPULSE_PERF_TRACE
            using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Ui.AdaptiveLayout");
#endif
            bool shortWindow = AdaptivePanelLayout.IsShortLandscape(Width, Height);
            bool nextSplit = !_queue.IsEditing && AdaptivePanelLayout.UseSplitPlayer(Width, Height);
            if (split != nextSplit)
            {
                split = nextSplit;
                // Move the existing deck container; waveforms and playback
                // state are never recreated on orientation changes.
                if (split)
                {
                    player.Children.Remove(deckScroll);
                    _queue.SetCenterDeck(deckScroll);
                }
                else
                {
                    _queue.SetCenterDeck(null);
                    player.Add(deckScroll, row: 1);
                }
                player.RowDefinitions[1].Height = split ? new GridLength(0) : GridLength.Auto;
            }
            player.RowSpacing = shortWindow ? 4 : 8;
            _queue.SetEditorLayout(_queue.IsEditing ? MeasurePanelLayout(_body.Width, _body.Height) : default, shortWindow);
            if (!split)
                deckScroll.MaximumHeightRequest = _body.Height * (shortWindow ? .43 : .56);
        }
        _queue.EditingChanged += editing =>
        {
            UpdatePlayerLayout();
            SectionTitleChanged?.Invoke();
            Grid.SetRowSpan(_queue, editing ? 3 : 1);
            _queue.ZIndex = editing ? 1 : 0;
            deckScroll.IsVisible = transport.IsVisible = !editing;
            if (editing) ResetDeckMotion();
            else ShowDecksAtRest();
            SyncUiFrames();
        };
        Status.IsVisible = false;
        Status.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Label.Text))
            {
                Status.IsVisible = !string.IsNullOrWhiteSpace(Status.Text);
            }
        };

        SizeChanged += (_, _) => UpdatePlayerLayout();
        _body.SizeChanged += (_, _) => UpdatePlayerLayout();
        _body.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsVisible)) UpdatePlayerLayout();
        };
        return player;
    }

    internal AdaptivePanelLayout MeasurePanelLayout(double width, double height) =>
        _workspace.MeasurePanelLayout(width, height, Width, Height);

    public MasterSpectrumView Spectrum { get; } = new();
    public DeckView CurrentDeck { get; private set; } = new();
    public DeckView IncomingDeck { get; private set; } = new();
    public Label Status { get; } = MixerStyle.Label("", 12, MixerColor.Muted);
    internal MixerTheme Theme { get; private set; } = MixerTheme.Default;
    internal event Action<MixerTheme>? ThemeChanged;
    public bool IsLightAppearance => Theme.IsLight;
    public View? Panel => CurrentInformationPage ?? _panelHost.Content;
    internal string SectionTitle => _djWorkspace is not null && Panel is null ? "DJ" : Panel switch
    {
        InformationPage page => page.Title,
        TrackLibraryPanel => "Медиатека",
        PlayerSettingsPanel => "Настройки",
        EqualizerPanel => "Эквалайзер",
        null when _queue.IsEditing => "Редактор очереди",
        null => "",
        _ => "LavPulse"
    };
    internal event Action? SectionTitleChanged;

    public event Action? PlayRequested;
    public event Action? PreviousRequested;
    public event Action? RestartCurrentRequested;
    public event Action? NextRequested;
    public event Action? AutoMixChanged;
#if WINDOWS
    public event Action? DjModeRequested;

    /// <summary>Uses the shared combined content-and-rails frame; notifications and page routes stay owned by the shell.</summary>
    public void ShowDjWorkspace(DjWorkspaceView? view)
    {
        if (ReferenceEquals(_djWorkspace, view)) return;
        if (_djWorkspace is DjWorkspaceView old)
        {
            ThemeChanged -= old.SetTheme;
            _body.Children.Remove(old);
        }
        _djWorkspace = view;
        foreach (var child in _body.Children)
            if (child is View item) item.IsVisible = view is null;
        if (view is not null)
        {
            view.SetTheme(Theme);
            ThemeChanged += view.SetTheme;
            _body.Add(view);
        }
        SectionTitleChanged?.Invoke();
    }
#endif
    public event Action? RepeatOneChanged;
    public event Action? EqualizerRequested;
    public event Action<bool>? EqualizerToggled;
    public event Action<TrackFile>? QueueRequested
    {
        add => _queue.TrackRequested += value;
        remove => _queue.TrackRequested -= value;
    }
    public event Action<TrackFile>? HistoryRequested
    {
        add => _queue.HistoryRequested += value;
        remove => _queue.HistoryRequested -= value;
    }
    public event Action? QueueClearRequested
    {
        add => _queue.ClearRequested += value;
        remove => _queue.ClearRequested -= value;
    }
    public event Action<TrackFile, TrackFile, bool>? QueueMoveRequested
    {
        add => _queue.MoveRequested += value;
        remove => _queue.MoveRequested -= value;
    }
    public event Action<TrackFile>? QueueRemoveRequested
    {
        add => _queue.RemoveRequested += value;
        remove => _queue.RemoveRequested -= value;
    }
    public Func<IReadOnlyList<TrackFile>,Point?,Task>? QueueActionsRequested
    {
        get => _queue.ActionsRequested;
        set => _queue.ActionsRequested = value;
    }
    public Func<IReadOnlyList<TrackFile>, ListEditAction, Task>? QueueSelectionActionRequested
    {
        get => _queue.SelectionActionRequested;
        set => _queue.SelectionActionRequested = value;
    }
    public Func<TrackFile,ListSwipeAction,Task>? QueueSwipeRequested
    {
        get => _queue.SwipeRequested;
        set => _queue.SwipeRequested = value;
    }
    public event Action? SettingsRequested;
    public event Action? LibraryRequested;
    public event Action<bool>? QueueEditingChanged
    {
        add => _queue.EditingChanged += value;
        remove => _queue.EditingChanged -= value;
    }

#if ANDROID
    public void ObserveAndroidQueueTouch(Android.Views.MotionEvent motion) => _queue.ObserveAndroidQueueTouch(motion);
#endif
    public bool IsQueueEditorOpen => _queue.IsEditing;
#if LAVPULSE_OWNED_WORKSPACE
    /// <summary>Routes the editor's open and Done controls to the window navigation owner.</summary>
    public Action<bool>? QueueEditingRequest
    {
        get => _queue.EditorChangeRequested;
        set => _queue.EditorChangeRequested = value;
    }
    public bool CanChangeQueueEditor => _queue.CanChangeEditor;
    public Action CaptureQueueEditorRestore() => _queue.CaptureEditorRestore();
    public bool TryDismissQueueTransient() => _queue.ExitDeleteMode() || (!_queue.IsEditing && _queue.DismissDeleteAction());
#endif
    public bool TryOpenQueueEditor() => Panel is null && _queue.OpenEditor();
    public bool TryNavigateQueueBack() => _queue.ExitDeleteMode() || TryCloseQueueEditor();
    public bool TryCloseQueueEditor() => _queue.CloseEditor() || _queue.DismissDeleteAction();
    public event Action<bool>? RecommendationsSelected
    {
        add => _queue.RecommendationsSelected += value;
        remove => _queue.RecommendationsSelected -= value;
    }

    public event Action<TrackFile>? RecommendationRequested
    {
        add => _queue.RecommendationRequested += value;
        remove => _queue.RecommendationRequested -= value;
    }
    public event Action? RecommendationsRefreshRequested
    {
        add => _queue.RecommendationsRefreshRequested += value;
        remove => _queue.RecommendationsRefreshRequested -= value;
    }

    public bool IsHandingOff => _queue.IsHandingOff;

    /// <summary>Creates the centered transport and its accessible actions.</summary>
    private Grid CreateTransport()
    {
        var controls = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            RowSpacing = 4
        };
#if IOS
        _equalizerToggle.WidthRequest = 52;
#endif
        _automix.Clicked += (_, _) => AutoMixChanged?.Invoke();
#if WINDOWS
        _djToggle.Clicked += (_, _) => DjModeRequested?.Invoke();
        SemanticProperties.SetDescription(_djToggle, "Открыть DJ-режим");
#endif
        _repeatOne.Clicked += (_, _) => RepeatOneChanged?.Invoke();
        _equalizer.Clicked += (_, _) => EqualizerRequested?.Invoke();
        _equalizerToggle.Toggled += (_, args) =>
        {
            if (!_syncingEqualizerToggle) EqualizerToggled?.Invoke(args.Value);
        };
        _settings.Clicked += (_, _) => SettingsRequested?.Invoke();
        _play.Clicked += (_, _) => PlayRequested?.Invoke();
        _previous.Pressed += (_, _) =>
        {
            CancelPreviousHold();
            _previousWasHeld = false;
            var hold = new CancellationTokenSource();
            _previousHold = hold;
            _ = DetectPreviousHoldAsync(hold);
        };
        _previous.Released += (_, _) => CancelPreviousHold();
        _previous.Clicked += (_, _) =>
        {
            if (!_previousWasHeld) PreviousRequested?.Invoke();
        };
        _next.Clicked += (_, _) => NextRequested?.Invoke();
        SemanticProperties.SetDescription(_next, "Переход к следующему треку");
        SemanticProperties.SetDescription(_previous, "Предыдущий трек. Долгое нажатие — начало текущего трека.");
        SemanticProperties.SetDescription(_equalizer, "Открыть эквалайзер");
        SemanticProperties.SetDescription(_equalizerToggle, "Эквалайзер");
        _equalizer.RemoveDynamicResource(BackgroundColorProperty);
        _equalizer.BackgroundColor = Colors.Transparent;
        _equalizer.BorderWidth = 0;
        _equalizer.CornerRadius = 8;
        _equalizerGroup.Content = new HorizontalStackLayout
        {
            Children = { _equalizer, _equalizerToggle }
        };
        var left = new HorizontalStackLayout
        {
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center,
            Spacing = 4,
            Children = { _automix,
#if WINDOWS
                _djToggle,
#endif
                _repeatOne }
        };
        var right = new HorizontalStackLayout
        {
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
            Spacing = 4,
            Children = { _equalizerGroup, _settings }
        };
        var primary = new HorizontalStackLayout
        {
            HorizontalOptions = LayoutOptions.Center,
            Spacing = 4,
            Children = { _previous, _play, _next }
        };
        controls.Add(left);
        controls.Add(right, 2);
        controls.Add(primary, row: 1);
        Grid.SetColumnSpan(primary, 3);
        bool wide = false;
        controls.SizeChanged += (_, _) =>
        {
            bool next = AdaptivePanelLayout.UseSingleRowTransport(controls.Width);
            if (next == wide) return;
            wide = next;
            controls.ColumnDefinitions[0].Width = controls.ColumnDefinitions[2].Width = wide ? GridLength.Star : GridLength.Auto;
            controls.ColumnDefinitions[1].Width = wide ? GridLength.Auto : GridLength.Star;
            Grid.SetColumnSpan(primary, wide ? 1 : 3);
            Grid.SetColumn(primary, wide ? 1 : 0);
            Grid.SetRow(primary, wide ? 0 : 1);
            controls.RowSpacing = wide ? 0 : 4;
        };
        return controls;
    }

    private async Task DetectPreviousHoldAsync(CancellationTokenSource hold)
    {
        try
        {
            await Task.Delay(PreviousHoldMilliseconds, hold.Token);
            if (!ReferenceEquals(_previousHold, hold) || !_previous.IsEnabled) return;
            _previousWasHeld = true;
            RestartCurrentRequested?.Invoke();
        }
        catch (OperationCanceledException) when (hold.IsCancellationRequested) { }
    }

    private void CancelPreviousHold()
    {
        var hold = _previousHold;
        _previousHold = null;
        if (hold is null) return;
        hold.Cancel();
        hold.Dispose();
    }

    public void SetRepeatOne(bool enabled)
    {
        if (_repeatAppearance == enabled) return;
        _repeatAppearance = enabled;
        MixerStyle.UseColor(_repeatOne, BackgroundColorProperty, enabled ? MixerColor.Selected : MixerColor.Card);
        SemanticProperties.SetDescription(_repeatOne, enabled ? "Повтор одного трека включён" : "Повтор одного трека выключен");
    }

    public void SetEqualizerEnabled(bool enabled)
    {
        if (_equalizerAppearance != enabled)
        {
            _equalizerAppearance = enabled;
            MixerStyle.UseColor(_equalizerGroup, BackgroundColorProperty, enabled ? MixerColor.Selected : MixerColor.Button);
        }
        if (_equalizerToggle.IsToggled == enabled) return;
        _syncingEqualizerToggle = true;
        try { _equalizerToggle.IsToggled = enabled; }
        finally { _syncingEqualizerToggle = false; }
    }

    /// <summary>Replaces the player controls above the shared spectrum.</summary>
    public void ShowPanel(View? panel) => ShowPanel(panel, closeQueueEditor: true);

    /// <summary>Applies a provisional primary panel without closing the queue editor before commit.</summary>
    public void ShowPanel(View? panel, bool closeQueueEditor)
    {
        TryDismissActionOverlay();
        if (_panelHost.Content is TrackLibraryPanel previous) previous.ScanAnimationChanged -= SyncUiFrames;
        _coveredPanelState = null;
        _panelHost.Content = panel;
        if (panel is not null && closeQueueEditor) _queue.CloseEditor();
        _panelHost.IsVisible = panel is not null && !IsInformationPageOpen;
        _body.IsVisible = panel is null && !IsInformationPageOpen;
        if (panel is TrackLibraryPanel library)
        {
            library.ScanAnimationChanged += SyncUiFrames;
            if (!IsInformationPageOpen) library.RefreshMixRhythm();
        }
        SectionTitleChanged?.Invoke();
        SyncUiFrames();
    }

    /// <summary>Finishes the committed primary panel change.</summary>
    public void CommitPrimaryPanel()
    {
        if (_panelHost.Content is not null) _queue.CloseEditor();
    }

    /// <summary>Applies the saved palette and timeline settings to the player.</summary>
    public void ApplyAppearance(PlayerSettings settings) =>
        ApplyAppearance(settings, MixerTheme.SystemTheme);

    public void ApplyAppearance(PlayerSettings settings, AppTheme systemTheme)
    {
        var theme = MixerTheme.Create(settings, systemTheme, Theme);
        bool themeChanged = !ReferenceEquals(Theme, theme);
        if (themeChanged)
        {
            bool refreshIcons = theme.IsLight != Theme.IsLight;
            Theme = theme;
            MixerStyle.ApplyTheme(Resources, theme, refreshIcons);
            BackgroundColor = theme[MixerColor.Background];
            _queue.SetTheme(theme);
        }
        _queue.ListSettings = settings;
        CurrentDeck.SetAppearance(settings, theme);
        IncomingDeck.SetAppearance(settings, theme);
        Spectrum.SetAppearance(theme, settings);
        if (themeChanged) ThemeChanged?.Invoke(theme);
    }

#if LAVPULSE_NEXT_SHARED_UI
    public void ConfigureQueueSearch(Func<TrackFile, TrackDisplayMetadata?> metadata) => _queue.SearchMetadata = metadata;
    public bool TryUnfocusListSearch() => Panel switch
    {
        TrackLibraryPanel library => library.TryUnfocusSearch(),
        InformationPage page => page.UnfocusSearch?.Invoke() == true,
        null => _queue.TryUnfocusSearch(),
        _ => false
    };
#endif

    public void ShowQueue(IReadOnlyList<TrackFile> tracks, TrackFile? current, TrackFile? next, int playedCount, Func<TrackFile, QueueTrackItem> read)
        => ShowQueue(tracks, current, playedCount, read);

    public void ShowQueue(IReadOnlyList<TrackFile> tracks, TrackFile? current, int playedCount, Func<TrackFile, QueueTrackItem> read)
        => _queue.ShowQueue(tracks, current, playedCount, read);

    public void ShowRecommendations(IReadOnlyList<TrackFile> tracks, string message, Func<TrackFile, QueueTrackItem> read)
        => _queue.ShowRecommendations(tracks, message, read);

    public void SetMasterTempo(MasterTempoStatus status)
    {
        bool visible = status.Enabled && (status.TargetBpm.HasValue || status.EffectiveBpm.HasValue);
        if (_masterTempoLabel.IsVisible != visible) _masterTempoLabel.IsVisible = visible;
        if (!visible) { _shownMasterTempo = null; return; }
        var shown = (Effective: status.EffectiveBpm is { } effective ? (double?)Math.Round(effective) : null,
            Target: status.TargetBpm is { } target ? (double?)Math.Round(target) : null, status.PitchPreserved);
        if (_shownMasterTempo == shown) return;
        _shownMasterTempo = shown;
        string text = shown.Effective is { } actual ? $"Сет ≈{actual:0} BPM" : "Сет";
        if (shown.Target is { } desired && shown.Target != shown.Effective)
            text += $" → {desired:0} BPM";
        if (!status.PitchPreserved) text += " · без растяжения";
        if (_masterTempoLabel.Text != text) _masterTempoLabel.Text = text;
    }

    public void ShowCurrent(CachedTrack? track) => _queue.ShowCurrent(track);
    public void ShowQueueFeed() => _queue.SelectRecommendations(false);
    public Task BeginMixAsync(CachedTrack track, TrackFile? file) => _queue.BeginMixAsync(track, file);
    public Task FinishMixAsync(CachedTrack track, Action refreshQueue) => _queue.FinishMixAsync(track, refreshQueue);

    /// <summary>Reflects playback state and the availability of a prepared incoming track.</summary>
    public void SetTransport(bool canPlay, bool playing, bool canMix, bool canGoBack, bool automix)
    {
        _queue.SetPlaybackState(playing);
        if (_playIconPlaying != playing)
        {
            _playIconPlaying = playing;
            MixerStyle.UseIcon(_play, ImageButton.SourceProperty, playing ? PauseIcon : PlayIcon);
            SemanticProperties.SetDescription(_play, playing ? "Пауза" : "Воспроизвести");
        }
        _play.IsEnabled = canPlay;
        _next.IsEnabled = canMix;
        _previous.IsEnabled = canGoBack;
        if (!canGoBack) CancelPreviousHold();
        if (_autoMixAppearance != automix)
        {
            _autoMixAppearance = automix;
            MixerStyle.UseColor(_automix, BackgroundColorProperty, automix ? MixerColor.Selected : MixerColor.Card);
            SemanticProperties.SetDescription(_automix, automix ? "Автомикс включён" : "Автомикс выключен");
        }
    }

    /// <summary>Enables direct Explorer drops through the app's native Windows drag router.</summary>
    public void BindFileDrops(Func<bool> canDrop, Func<IReadOnlyList<TrackFile>, Task> receive)
    {
#if WINDOWS
        WindowsTrackDrag.AddTarget(this, canDrop, receive);
#endif
    }
}



