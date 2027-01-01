using Laveyana.Audio.Playback;
using Microsoft.Maui.Controls.Shapes;

namespace Laveyana.LavPulse.Controls;

/// <summary>Shows the current cover next to the queue and animates the handoff between both halves.</summary>
internal sealed partial class TrackQueueView : Grid
{
    private const int RowStride = TrackListLayout.Stride;
    private const int ViewportHeight = 236;
    private const int CoverInfoGap = 8;
    private TrackCard _current = new(TextAlignment.Start);
    private TrackCard _incoming = new(TextAlignment.Start);
    private readonly Grid _coverHost = new() { IsClippedToBounds = true };
    private View? _centerDeck;
    private readonly Grid _centerHost = new()
    {
        RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
        RowSpacing = 6,
        IsClippedToBounds = true
    };
    private readonly Label _centerAudioInfo = MixerStyle.Label("", MixerStyle.PhoneFont(12, 11), MixerColor.Muted);
    private readonly VerticalStackLayout _queue;
    private readonly View _feedSelector;
    private readonly Grid _right;
    private readonly Grid _editorHeader;
    private readonly VerticalStackLayout _editorSideActions = new()
    {
        IsVisible = false,
        Spacing = 8,
        VerticalOptions = LayoutOptions.Start
    };
    private bool _wideEditor;
    private bool _doneOnRail;
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
    private ContentView? _externalEditorActions;
    private AdaptivePanelLayout _lastEditorLayout;
    private bool _lastEditorShortWindow, _movingEditorRail;
#endif
    private readonly Button _editorDone = MixerStyle.Button("Готово", primary: true, icon: "player_confirm.png");
    private readonly Label _editorHint = MixerStyle.Label("", 11, MixerColor.Muted);
    private readonly Button _clearQueue = MixerStyle.Button("Очистить");
    private readonly ListEditToolbar _editToolbar;
    private bool _selectionActionRunning;
    internal Func<IReadOnlyList<TrackFile>, ListEditAction, Task>? SelectionActionRequested { get; set; }
    private readonly Button _queueTab = MixerStyle.Button("Очередь", icon: "player_queue.png", stacked: true);
    private readonly Button _recommendationsTab = MixerStyle.Button("Рекомендации", icon: "player_recommendations.png", stacked: true);
    private readonly TrackListView<TrackFile, QueueTrackRow> _queueScroll;
    private readonly TrackListView<TrackFile, QueueTrackRow> _recommendations;
    private IReadOnlyList<TrackFile> _tracks = [];
    private IReadOnlyList<TrackFile> _recommendedTracks = [];
    private Func<TrackFile, QueueTrackItem>? _readRecommendation;
    private Func<TrackFile, QueueTrackItem>? _readRow;
    private int _playedCount;
    private TrackFile? _currentTrack;
    private IDrawable? _masterSpectrum;
    private bool _showRecommendations;
    private bool _deletingTracks;
    private readonly HashSet<TrackFile> _checkedTracks = [];
    internal Func<IReadOnlyList<TrackFile>, Point?, Task>? ActionsRequested { get; set; }
    internal Func<TrackFile, ListSwipeAction, Task>? SwipeRequested { get; set; }
    internal PlayerSettings ListSettings { get; set; } = new();

    internal event Action<bool>? AnimationChanged;
    internal event Action<bool>? EditingChanged;
#if LAVPULSE_OWNED_WORKSPACE
    internal Action<bool>? EditorChangeRequested { get; set; }
#endif
    internal event Action? LibraryRequested;
    internal bool IsEditing { get; private set; }

    public TrackQueueView()
    {
        ColumnDefinitions = [new(GridLength.Star), new(0), new(GridLength.Star)];
        ColumnSpacing = MixerStyle.IsPhone ? 12 : 16;
        IsClippedToBounds = true;
        _queueScroll = new TrackListView<TrackFile, QueueTrackRow>(CreateRow, BindRow, ReleaseRow,
            // Keep views referenced by the native drag attached until the platform finishes.
            (file, row) => ReferenceEquals(file, _dragging) || ReferenceEquals(row, _dropTarget))
        {
            MaximumHeightRequest = ViewportHeight
        };
        _recommendations = new TrackListView<TrackFile, QueueTrackRow>(CreateRecommendationRow, BindRecommendationRow, ReleaseRow)
        {
            HeightRequest = TrackListLayout.RowHeight,
            IsVisible = false
        };
        _recommendations.SetItems([], "Начните воспроизведение трека");
        _recommendations.RowsRefreshed += SyncRowClock;
        Loaded += (_, _) =>
        {
            if (_focusWindow is null && Window is { } window)
            {
                _focusWindow = window;
                window.Deactivated += OnWindowDeactivated;
            }
            if (!_rowAnimationsEnabled) return;
            ScheduleQueuePosition();
            ArmQueueReturn();
            SyncRowClock();
        };
        Unloaded += (_, _) =>
        {
            if (_focusWindow is { } window)
            {
                _focusWindow = null;
                window.Deactivated -= OnWindowDeactivated;
            }
            bool animationsEnabled = _rowAnimationsEnabled;
            Reset();
            _rowAnimationsEnabled = animationsEnabled;
        };
        _feedSelector = CreateFeedSelector();
        _editorDone.IsVisible = false;
        _editorDone.HorizontalOptions = LayoutOptions.Fill;
        _editorDone.Clicked += (_, _) => RequestEditorChange(false);
        _clearQueue.HorizontalOptions = LayoutOptions.End;
        _clearQueue.IsEnabled = false;
        SemanticProperties.SetDescription(_clearQueue, "Очистить очередь");
        _clearQueue.Clicked += (_, _) =>
        {
            if (IsEditing && CanEditRows && _dragging is null && _tracks.Count > 0)
                ClearRequested?.Invoke();
        };
        _editToolbar = new ListEditToolbar(false, () => RequestEditorChange(false), ExecuteSelectionActionAsync);
        _editToolbar.SizeChanged += (_, _) => UpdateQueueViewport();
        UpdateEditorActions();
        var title = MixerStyle.Label("Редактор очереди", MixerStyle.PhoneFont(19, 16), bold: true);
        title.VerticalOptions = LayoutOptions.Center;
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
#if WINDOWS
        title.IsVisible=false;
#endif
        _editorHeader = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = 6,
            RowSpacing = 4,
            IsVisible = false
        };
        _editorHeader.Add(title);
        _editorHeader.Add(_clearQueue, column: 1);
        _editorHeader.Add(_editToolbar, row: 1);
        Grid.SetColumnSpan(_editToolbar, 2);
        _editorHint.IsVisible = false;
        _queue = new VerticalStackLayout
        {
            Spacing = 7,
            Children = { _feedSelector, _editorHeader, _editorHint, _queueScroll, _recommendations }
        };
#if LAVPULSE_NEXT_SHARED_UI
        AddQueryBars();
#endif
        _editorHeader.SizeChanged += (_, _) => UpdateQueueViewport();
        _editorHint.SizeChanged += (_, _) => UpdateQueueViewport();
        _feedSelector.SizeChanged += (_, _) => UpdateQueueViewport();
#if WINDOWS
        ConfigureWindowsQueueInput();
#endif
        _queueScroll.Scrolled += OnQueueScrolled;
        _queueScroll.ContentSizeChanged += ScheduleQueuePosition;
        _queueScroll.RowsRefreshed += SyncRowClock;
        _outsideSwipeTap.Tapped += (_, args) =>
        {
            if (_swipeRow is { } row && args.GetPosition(row) is { } point &&
                (point.X < 0 || point.X >= row.Width || point.Y < 0 || point.Y >= row.Height))
                DismissDeleteAction();
        };
        _queueScroll.SizeChanged += (_, _) => ScheduleQueuePosition();
        _queueScroll.ViewportSizeChanged += () =>
        {
            _returnScrollAttempts = 0;
            if (!IsEditing && PlayerQueueIdle && _currentTrack is not null && !_showRecommendations)
                _followingTrack = true;
            ScheduleQueuePosition();
        };
        SetTabColors();
        _right = new Grid
        {
            ColumnDefinitions = [new(0), new(GridLength.Star), new(0)],
            RowDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            RowSpacing = 0
        };
        _right.Add(_queue, 1, 0);
        _right.Add(_editorDone, 1, 1);
        _right.Add(_editorSideActions, 2, 0);
        _editorDone.SizeChanged += (_, _) => UpdateQueueViewport();
        _incoming.IsVisible = false;
        _coverHost.Children.Add(_current);
        _coverHost.Children.Add(_incoming);
        this.Add(_coverHost);
        this.Add(_right, 2);
        SizeChanged += (_, _) =>
        {
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
            // A resized queue viewport invalidates native drag coordinates,
            // even when the external rail's internal grid widths stay zero.
            if (IsEditing && _dragging is not null) EndDrag();
#endif
            UpdatePlaybackColumns();
            UpdateQueueViewport();
        };
        _right.SizeChanged += (_, _) =>
        {
            if (IsEditing || _right.Width <= 0) return;
            bool iconOnly = _right.Width < 205;
            _queueTab.Text = iconOnly ? "" : "Очередь";
            _recommendationsTab.Text = iconOnly ? "" : "Рекомендации";
        };
        _coverHost.SizeChanged += (_, _) => ResizePlaybackCovers();
        _centerAudioInfo.IsVisible = false;
        _centerAudioInfo.LineBreakMode = LineBreakMode.WordWrap;
        _centerAudioInfo.MaxLines = 5;
        _current.StorageChanged += UpdateCenterAudioInfo;
        _incoming.StorageChanged += UpdateCenterAudioInfo;
        var centerInfoTap = new TapGestureRecognizer();
        centerInfoTap.Tapped += async (_, _) => { if (_current.Displayed is { } track && _current.OpenInfo is { } open) await open(track); };
        _centerAudioInfo.GestureRecognizers.Add(centerInfoTap);
        SemanticProperties.SetHint(_centerAudioInfo, "Открывает информацию о треке");
        // Keep file details beside the artwork, not centered over the deck.
        // The metadata does not participate in horizontal waveform sizing.
        _centerAudioInfo.HorizontalTextAlignment = TextAlignment.Start;
        _centerAudioInfo.HorizontalOptions = LayoutOptions.Start;
        _centerAudioInfo.VerticalOptions = LayoutOptions.Start;
        _centerHost.Add(_centerAudioInfo);
        _centerHost.SizeChanged += (_, _) => UpdateCenterDeckViewport();
        _centerAudioInfo.SizeChanged += (_, _) => UpdateCenterDeckViewport();
    }

    internal void SetCenterDeck(View? deck)
    {
        if (ReferenceEquals(_centerDeck, deck)) return;
        if (_centerDeck is not null)
        {
            _centerHost.Children.Remove(_centerDeck);
            _centerDeck.VerticalOptions = LayoutOptions.Fill;
            Children.Remove(_centerHost);
        }
        _centerDeck = deck;
        if (deck is not null)
        {
            // The waveform scroll view fills the width of the bounded star
            // row, anchored at its lower edge above the transport controls.
            deck.HorizontalOptions = LayoutOptions.Fill;
            deck.VerticalOptions = LayoutOptions.End;
            _centerHost.Add(deck, row: 1);
            this.Add(_centerHost, 1);
            UpdateCenterAudioInfo();
        }
        UpdatePlaybackColumns();
    }

    private void UpdateCenterAudioInfo()
    {
        var track = _current.Displayed;
        string text = _current.FormatTrackInfo(compact: true);
        if (_centerAudioInfo.Text != text) _centerAudioInfo.Text = text;
        _centerAudioInfo.IsVisible = track is not null;
        UpdateCenterDeckViewport();
    }

    private void UpdateCenterDeckViewport()
    {
        if (_centerDeck is not { } deck || _centerHost.Height <= 0) return;
        double header = _centerAudioInfo.IsVisible ? Math.Max(0, _centerAudioInfo.Height) : 0;
        double available = Math.Max(0, _centerHost.Height - header - _centerHost.RowSpacing);
        if (deck.MaximumHeightRequest != available) deck.MaximumHeightRequest = available;
    }

    private void UpdatePlaybackColumns()
    {
        if (IsEditing) return;
        bool split = _centerDeck is not null;
        ColumnSpacing = split ? 10 : 0;
        // Equal outer rails guarantee that the center of both waveforms
        // coincides with the center of the player at every window width.
        double rail = split ? AdaptivePanelLayout.PlaybackSideWidth(Width) : 0;
        SetColumnWidth(0, split ? new GridLength(rail) : GridLength.Star);
        SetColumnWidth(1, split ? GridLength.Star : new GridLength(0));
        SetColumnWidth(2, split ? new GridLength(rail) : GridLength.Star);
        // With a collapsed middle column, add only one real gutter.
        _right.Margin = split ? new Thickness(0) : new Thickness(MixerStyle.IsPhone ? 12 : 16, 0, 0, 0);
        ResizePlaybackCovers();
    }

    private void SetColumnWidth(int column, GridLength width)
    {
        if (!ColumnDefinitions[column].Width.Equals(width)) ColumnDefinitions[column].Width = width;
    }

    private void ResizePlaybackCovers()
    {
        if (IsEditing || _coverHost.Width <= 0 || _coverHost.Height <= 0) return;
        double width = _coverHost.Width;
        bool compact = _centerDeck is not null;
        double infoWidth = compact ? 0 : Math.Min(width * .48, MixerStyle.PhoneFont(94, 70));
        double preferred = compact ? Math.Min(202, width) : Math.Clamp(Width * .29, 116, 202) * 1.1;
        double side = Math.Max(1, Math.Min(preferred,
            Math.Min(width - infoWidth - (compact ? 0 : CoverInfoGap), _coverHost.Height - (compact ? 64 : 52))));
        _current.ResizeCover(side, width, compact);
        _incoming.ResizeCover(side, width, compact);
    }

#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
    /// <summary>Moves the existing editor actions without moving the track list or its rows.</summary>
    internal void SetWorkspaceRails(ContentView? navigation, ContentView? actions)
    {
        if ((navigation is null) != (actions is null))
            throw new ArgumentException("Both workspace rails must be supplied together.");
        if (actions is not null && !IsEditing) return;
        if (ReferenceEquals(_externalEditorActions, actions)) return;
        if (actions is not null && (actions.Content is not null || navigation!.Content is not null))
            throw new InvalidOperationException("The workspace rails are already occupied.");

        _movingEditorRail = true;
        try
        {
            EndDrag();
            DismissDeleteAction();
            if (_externalEditorActions is not null)
            {
                _externalEditorActions.Content = null;
                _right.Add(_editorSideActions, 2, 0);
            }
            _externalEditorActions = actions;
            if (actions is not null)
            {
                _right.Children.Remove(_editorSideActions);
                actions.Content = _editorSideActions;
            }
        }
        finally { _movingEditorRail = false; }

        // Navigation stays empty and reserves the opposite width so that the
        // list and its existing track rows remain centered.
        SetEditorLayout(_lastEditorLayout, _lastEditorShortWindow);
    }
#endif

    /// <summary>Uses the shared panel rails only while editing.</summary>
    internal void SetEditorLayout(AdaptivePanelLayout layout, bool shortWindow = false)
    {
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
        _lastEditorLayout = layout;
        _lastEditorShortWindow = shortWindow;
        if (_movingEditorRail) return;
        bool external = _externalEditorActions is not null;
#else
        const bool external = false;
#endif
        var policy = QueueEditorRailLayout.Resolve(layout, IsEditing, shortWindow, external);
        bool wide = policy.Wide;
        double left = policy.Left;
        double right = policy.Right;
        double gap = policy.Gap;
        _clearQueue.LineBreakMode = LineBreakMode.WordWrap;
        bool geometryChanged = _right.ColumnDefinitions[0].Width.Value != left ||
            _right.ColumnDefinitions[2].Width.Value != right || _right.ColumnSpacing != gap;
        if (geometryChanged)
        {
            EndDrag();
            _right.ColumnDefinitions[0].Width = new GridLength(left);
            _right.ColumnDefinitions[2].Width = new GridLength(right);
            _right.ColumnSpacing = gap;
        }
        _editorSideActions.Margin = new Thickness(policy.Gutter, 0, 0, 0);
        bool doneOnRail = policy.DoneOnRail;
        if (_doneOnRail != doneOnRail)
        {
            _doneOnRail = doneOnRail;
            if (doneOnRail)
            {
                _right.Children.Remove(_editorDone);
                _editorSideActions.Children.Add(_editorDone);
            }
            else
            {
                _editorSideActions.Children.Remove(_editorDone);
                _right.Add(_editorDone, 1, 1);
            }
        }
        _editorDone.LineBreakMode = LineBreakMode.WordWrap;
        _editorHint.IsVisible = IsEditing && !shortWindow;
        if (_wideEditor == wide)
        {
            if (IsEditing) UpdateQueueViewport();
            return;
        }

        // A native drag can outlive its old geometry during a window resize.
        // Cancel it rather than applying a drop against a different viewport.
        EndDrag();
        _wideEditor = wide;
        if (wide)
        {
            _editorHeader.Children.Remove(_clearQueue);
            _clearQueue.HorizontalOptions = LayoutOptions.Fill;
            Grid.SetColumn(_clearQueue, 0);
            Grid.SetRow(_clearQueue, 0);
            _editorSideActions.Children.Insert(0, _clearQueue);
        }
        else
        {
            _editorSideActions.Children.Remove(_clearQueue);
            _clearQueue.HorizontalOptions = LayoutOptions.End;
            _editorHeader.Add(_clearQueue, column: 1);
        }
        _editorSideActions.IsVisible = wide;
        _editorHeader.IsVisible = IsEditing;
        UpdateQueueViewport();
    }

    private void UpdateQueueViewport()
    {
        double header = IsEditing
            ? (_editorHeader.IsVisible ? Math.Max(_wideEditor ? 20 : 44, _editorHeader.Height) + _queue.Spacing : 0)
                + (_editorHint.IsVisible ? Math.Max(16, _editorHint.Height) + _queue.Spacing : 0)
            : Math.Max(0, _feedSelector.Height);
#if LAVPULSE_NEXT_SHARED_UI
        if (IsEditing && _editorQuery.IsVisible) header += Math.Max(42, _editorQuery.Height) + _queue.Spacing;
#endif
        double footer = IsEditing && !_doneOnRail ? Math.Max(44, _editorDone.Height) : 0;
        double available = Height > 0 ? Math.Max(0, Height - header - footer - _queue.Spacing) : ViewportHeight;
        double maximum = IsEditing ? available : Math.Min(available, ViewportHeight);
        _queueScroll.MaximumHeightRequest = maximum;
        double viewport = Math.Min(TrackRowsHeight, maximum);
        _queueScroll.HeightRequest = viewport;
        _recommendations.MaximumHeightRequest = maximum;
        _recommendations.HeightRequest = Math.Min(maximum, Math.Max(TrackListLayout.RowHeight,
            _recommendedTracks.Count * RowStride));
        _queueScroll.SetEndPadding(!IsEditing && _tracks.Count > 0 ? QueueViewport.EndPadding(viewport, TrackListLayout.RowHeight) : 0);
        ScheduleQueuePosition();
    }

    public event Action<TrackFile>? TrackRequested;
    public event Action<TrackFile>? HistoryRequested;
    public event Action? ClearRequested;
    public event Action<TrackFile, TrackFile, bool>? MoveRequested;
    public event Action<TrackFile>? RemoveRequested;
    public event Action<bool>? RecommendationsSelected;
    public event Action<TrackFile>? RecommendationRequested;
    public event Action? RecommendationsRefreshRequested;
    private MixerTheme _theme = MixerTheme.Default;

    internal void SetTheme(MixerTheme theme)
    {
        _theme = theme;
        _current.ApplyPalette(theme.Artwork);
        _incoming.ApplyPalette(theme.Artwork);
        _queueScroll.Refresh(force: true);
        _recommendations.Refresh(force: true);
    }

    /// <summary>Groups the two playback sources in a single segmented control.</summary>
    private View CreateFeedSelector()
    {
        _queueTab.CornerRadius = _recommendationsTab.CornerRadius = 7;
        ToolTipProperties.SetText(_queueTab, "Очередь");
        ToolTipProperties.SetText(_recommendationsTab, "Рекомендации");
        if (MixerStyle.IsPhone)
        {
            _queueTab.FontSize = _recommendationsTab.FontSize = 10;
            _queueTab.Padding = _recommendationsTab.Padding = new Thickness(1, 4);
            _queueTab.LineBreakMode = _recommendationsTab.LineBreakMode = LineBreakMode.TailTruncation;
        }
        _queueTab.Clicked += (_, _) =>
        {
            if (_showRecommendations) SelectRecommendations(false);
            else RequestEditorChange(true);
        };
        _recommendationsTab.Clicked += (_, _) =>
        {
            if (_showRecommendations) RecommendationsRefreshRequested?.Invoke();
            else SelectRecommendations(true);
        };
        var library = MixerStyle.IconButton("player_folder.png", 44);
        library.CornerRadius = _queueTab.CornerRadius;
        SemanticProperties.SetDescription(library, "Открыть медиатеку");
        library.Clicked += (_, _) => LibraryRequested?.Invoke();
        var segments = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star), new(GridLength.Auto)] };
        segments.Add(_recommendationsTab);
        segments.Add(_queueTab, 1);
        segments.Add(library, 2);
        var selector = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = 2,
            Content = segments
        };
        MixerStyle.UseColor(selector, BackgroundColorProperty, MixerColor.Surface);
        MixerStyle.UseBrush(selector, Border.StrokeProperty, MixerColor.Border);
        return selector;
    }

    /// <summary>Switches the visible feed and tells playback which source to use.</summary>
    internal void SelectRecommendations(bool show)
    {
        if (_showRecommendations == show)
        {
            return;
        }
        DismissDeleteAction();
        if (show) CloseEditor();
        _showRecommendations = show;
        if (show)
        {
            ResetQueueInput();
            StopQueueReturn();
        }
        _queueScroll.IsVisible = !show;
        _recommendations.IsVisible = show;
#if LAVPULSE_NEXT_SHARED_UI
        UpdateQueryBars();
#endif
        SetTabColors();
        if (!show)
        {
            _queueScroll.Refresh(force: true);
            ScheduleQueuePosition();
            ArmQueueReturn();
        }
        else
        {
            _recommendations.Refresh(force: true);
            SyncRowClock();
        }
        RecommendationsSelected?.Invoke(show);
    }

    private void SetTabColors()
    {
        StyleTab(_queueTab, !_showRecommendations);
        StyleTab(_recommendationsTab, _showRecommendations);
        SemanticProperties.SetDescription(_queueTab, _showRecommendations ? "Открыть очередь" : "Редактировать очередь");
        SemanticProperties.SetDescription(_recommendationsTab, _showRecommendations ? "Обновить рекомендации" : "Рекомендации");
    }

    private static void StyleTab(Button button, bool selected)
    {
        MixerStyle.UseColor(button, BackgroundColorProperty, selected ? MixerColor.Selected : MixerColor.Surface);
        MixerStyle.UseColor(button, Button.TextColorProperty, selected ? MixerColor.Text : MixerColor.Muted);
    }

    /// <summary>Updates the queue model and rebinds only the visible window of rows.</summary>
    public void ShowQueue(IReadOnlyList<TrackFile> tracks, TrackFile? current, int playedCount, Func<TrackFile, QueueTrackItem> read)
    {
        if (!ReferenceEquals(_currentTrack, current))
            _followingTrack = current is not null && ((_switchingViewport && IsEditing) || CanFollowTrack);
#if LAVPULSE_NEXT_SHARED_UI
        bool sourceChanged = !ReferenceEquals(_tracks, tracks);
#endif
        _tracks = tracks;
        _checkedTracks.RemoveWhere(file => !tracks.Contains(file));
        UpdateEditorActions();
        _clearQueue.IsEnabled = !_selectionActionRunning && tracks.Count > 0;
        _currentTrack = current;
        _playedCount = playedCount;
        _readRow = read;
#if LAVPULSE_NEXT_SHARED_UI
        UpdateSearchSource(_tracks, sourceChanged);
#else
        _queueScroll.SetItems(_tracks, "Очередь пуста");
#endif
        UpdateQueueViewport();
    }

    public void ShowRecommendations(IReadOnlyList<TrackFile> tracks, string emptyMessage,
        Func<TrackFile, QueueTrackItem> read)
    {
        _recommendedTracks = tracks.Count <= 3 ? tracks : tracks.Take(3).ToArray();
        _readRecommendation = read;
        _recommendations.SetItems(_recommendedTracks, emptyMessage);
        UpdateQueueViewport();
    }

    private QueueTrackRow CreateRecommendationRow()
    {
        var row = new QueueTrackRow();
        row.AnimationStateChanged += SyncRowClock;
        row.AttachPrimaryTap(() =>
        {
            if (_showRecommendations && !IsEditing && !_queue.InputTransparent && _rowAnimationsEnabled &&
                row.File is { } file && _recommendedTracks.Contains(file))
                RecommendationRequested?.Invoke(file);
        });
        return row;
    }

    private void BindRecommendationRow(QueueTrackRow row, TrackFile file, int index)
    {
        row.Bind(file, index);
        row.SetEditorActions(false, false);
        row.SetSelectionMark(false, false);
        if (_readRecommendation is { } read)
            row.Show(read(file), false, false, _theme);
    }

    private void BindRow(QueueTrackRow row, TrackFile file, int index)
    {
        row.Bind(file, index);
        row.SetEditorActions(IsEditing, false);
        row.SetSelectionMark(IsEditing, _checkedTracks.Contains(file));
#if LAVPULSE_NEXT_SHARED_UI
        int queueIndex = _actualIndexes.GetValueOrDefault(file, index);
#else
        int queueIndex = index;
#endif
        if (_readRow is { } read)
            row.Show(read(file), ReferenceEquals(file, _currentTrack), queueIndex < _playedCount, _theme);
    }

    private void ReleaseRow(QueueTrackRow row)
    {
        if (ReferenceEquals(row, _swipeRow)) DismissDeleteAction();
        row.Unbind();
    }

    public void SetMasterSpectrum(IDrawable drawable) => _masterSpectrum = drawable;

    public void InvalidateMasterSpectrum()
    {
        if (_showRecommendations || _queue.Opacity == 0) return;
        foreach(var row in _queueScroll.RealizedRows)
            if(row.IsActivePlayback && _queueScroll.IsInViewport(row.Index)) row.InvalidateSpectrum();
    }

    private void RequestEditorChange(bool editing)
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (EditorChangeRequested is { } request)
        {
            request(editing);
            return;
        }
#endif
        if (editing) OpenEditor();
        else CloseEditor();
    }

#if LAVPULSE_OWNED_WORKSPACE
    // A provisional close must not discard the editor selection or saved viewport
    // if the navigation engine cancels after applying the change.
    internal Action CaptureEditorRestore()
    {
        bool editing = IsEditing, recommendations = _showRecommendations, deleting = _deletingTracks;
        var checkedTracks = _checkedTracks.ToArray();
        double offset = _queueScroll.ScrollY, playerOffset = _playerOffset;
        long? playerInteraction = _lastPlayerInteraction, editorInteraction = _lastEditorInteraction;
        return () =>
        {
            if (IsEditing != editing) SetEditing(editing);
            SelectRecommendations(recommendations);
            _checkedTracks.Clear();
            _checkedTracks.UnionWith(checkedTracks.Where(_tracks.Contains));
            _deletingTracks = editing && deleting;
            _playerOffset = playerOffset;
            _lastPlayerInteraction = playerInteraction;
            _lastEditorInteraction = editorInteraction;
            _followingTrack = false;
            _restorePlayerOffset = offset;
            _switchingViewport = true;
            UpdateEditorActions();
            _queueScroll.Refresh(force: true);
            ScheduleQueuePosition();
            ArmQueueReturn();
        };
    }

    internal bool CanChangeEditor => _dragging is null && !_selectionActionRunning;
#endif

    internal bool OpenEditor()
    {
        if (IsEditing || !_rowAnimationsEnabled || !_queueTab.IsVisible || _queue.InputTransparent) return false;
        SelectRecommendations(false);
        SetEditing(true);
        return true;
    }

    internal bool CloseEditor()
    {
        if (!IsEditing) return false;
        EndDrag();
        DismissDeleteAction();
        SetEditing(false);
        return true;
    }

    internal bool ExitDeleteMode() => SetDeleteMode(false);

    private bool SetDeleteMode(bool deleting)
    {
        if (!IsEditing || _deletingTracks == deleting || _dragging is not null || (deleting && !CanEditRows)) return false;
        _deletingTracks = deleting;
        UpdateEditorActions();
        _queueScroll.Refresh(force: true);
        return true;
    }

    private async Task ExecuteSelectionActionAsync(ListEditAction action)
    {
        if (!IsEditing || !CanEditRows || _dragging is not null || _selectionActionRunning ||
            _checkedTracks.Count == 0 || SelectionActionRequested is not { } execute) return;
        var files = _tracks.Where(_checkedTracks.Contains).ToArray();
        _selectionActionRunning = true;
        UpdateEditorActions();
        try { await execute(files, action); }
        finally
        {
            _selectionActionRunning = false;
            UpdateEditorActions();
        }
    }

    private void UpdateEditorActions()
    {
        _editToolbar.Update(IsEditing, _selectionActionRunning, _checkedTracks.Count,
            _checkedTracks.Count == 1,
            _checkedTracks.Count == 1 && _checkedTracks.First().LocalPath is not null,
            SelectionActionRequested is not null);
        _editorDone.IsEnabled = !_selectionActionRunning;
        SemanticProperties.SetDescription(_editToolbar, "Отметьте треки. Для изменения порядка используйте ручку перетаскивания.");
        _clearQueue.IsEnabled = !_selectionActionRunning && _tracks.Count > 0;
        _editorHint.Text = "Отметьте треки. Перетаскивание за ручку — изменение порядка.";
    }

    private void SetEditing(bool editing)
    {
        DismissDeleteAction();
        PrepareViewportChange(editing);
        IsEditing = editing;
        _checkedTracks.Clear();
        _deletingTracks = false;
        UpdateEditorActions();
        _feedSelector.IsVisible = !editing;
        _editorHeader.IsVisible = editing;
        _editorHint.IsVisible = _editorDone.IsVisible = editing;
        if (editing) ResetCoverTransition();
        _coverHost.IsVisible = !editing;
        Grid.SetColumn(_right, editing ? 0 : 2);
        Grid.SetColumnSpan(_right, editing ? 3 : 1);
        if (editing) _right.Margin = new Thickness(0);
        else UpdatePlaybackColumns();
#if LAVPULSE_NEXT_SHARED_UI
        UpdateQueryBars();
#endif
        EditingChanged?.Invoke(editing);
        UpdateQueueViewport();
        _queueScroll.Refresh(force: true);
        ArmQueueReturn();
    }

    private int IndexOf(TrackFile file)
    {
#if LAVPULSE_NEXT_SHARED_UI
        var rows = _visibleTracks;
#else
        var rows = _tracks;
#endif
        for (int i = 0; i < rows.Count; i++)
        {
            if (ReferenceEquals(rows[i], file)) return i;
        }
        return -1;
    }
}
