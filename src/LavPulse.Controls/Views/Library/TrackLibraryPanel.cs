using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed record TrackLibrarySelection(IReadOnlyList<TrackFolderSource> Folders, TrackFile? File,
    bool Local);

/// <summary>Browses saved imports or a selected source and displays the tracks in expanded folders.</summary>
public sealed partial class TrackLibraryPanel : ContentView
{
    private bool _editing;
    public Action<TrackLibrarySelection, bool>? BackgroundScanRequested { get; set; }

    private Func<TrackFile, bool>? _readMixRhythm;

    public void ConfigureMixRhythm(Func<TrackFile, bool> read)
    {
        _readMixRhythm = read;
        _catalogBrowser?.ConfigureMixRhythm(read);
        RefreshMixRhythm();
    }

    public void RefreshMixRhythm()
    {
        if (_closed) return;
        if (_local && !_catalogMode)
            foreach (var row in _tree.RealizedRows)
                row.RefreshMixRhythm();
        if (_catalogMode) _catalogBrowser?.RefreshMixRhythm();
    }

    public void RefreshCompletedAnalysis(string path)
    {
        if (_closed || !_local) return;
        _metadataCache.Invalidate(new HashSet<string>(StringComparer.Ordinal) { path });
        foreach (var row in _rows)
            if (row.File?.LocalPath == path) row.RefreshMetadata();
        RefreshTrackStorageSize(path);
    }
    public void RefreshImportedMetadata(IEnumerable<string> paths)
    {
        if (_closed || !_local) return;
        var changed = new HashSet<string>(paths, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _metadataCache.Invalidate(changed);
        foreach (var row in _rows)
            if (row.File?.LocalPath is { } path && changed.Contains(path)) row.RefreshMetadata();
    }
    private readonly HashSet<TreeRow> _checkedRows = [];
    private readonly ListEditToolbar _editToolbar;
    public Func<IReadOnlyList<TrackLibrarySelection>, ListEditAction, Task>? SelectionActionRequested { get; set; }
    private Func<IReadOnlyList<TrackLibrarySelection>, Point?, Task>? _listActions;
    private Func<TrackLibrarySelection,ListSwipeAction,Task>? _swipeAction;
    private PlayerSettings _listSettings = new();

    public void ConfigureListActions(PlayerSettings settings,
        Func<IReadOnlyList<TrackLibrarySelection>,Point?,Task> actions,
        Func<TrackLibrarySelection,ListSwipeAction,Task> swipe)
    {
        _listSettings = settings;
        _listActions = actions;
        _swipeAction = swipe;
    }

    private Task ExecuteListActionAsync(TreeRow row, ListSwipeAction action, Point? anchor = null) =>
        RunAsync(async () =>
        {
            if (action == ListSwipeAction.Menu)
            {
                if (_listActions is { } menu) await menu([SelectionFor(row)], anchor);
            }
            else if (_swipeAction is { } swipe) await swipe(SelectionFor(row),action);
            if (!_token.IsCancellationRequested && _local &&
                action is not (ListSwipeAction.AddToQueue or ListSwipeAction.PlayNext or ListSwipeAction.RemoveFromQueue))
                await ShowRootAsync(await _openLibrary(),local:true,preservePosition:true);
            // Local queue-only actions cannot change folder membership. Keep
            // the current row identities, pinned parents, artwork and offset.
            // RunAsync's finally still refreshes enabled/analysis row state.
        }, "Не удалось выполнить действие");

    private Task ExecuteSelectionActionAsync(ListEditAction action)
    {
        if (!_editing || _busy || _checkedRows.Count == 0 || SelectionActionRequested is not { } execute)
            return Task.CompletedTask;
        // Keep tree order, not checkbox click order, for playback and batch imports.
#if LAVPULSE_NEXT_SHARED_UI
        var selections = (_searchForest is { } forest ? _rows.Concat(forest).Distinct() : _rows)
            .Where(_checkedRows.Contains).Select(SelectionFor).ToArray();
#else
        var selections = _rows.Where(_checkedRows.Contains).Select(SelectionFor).ToArray();
#endif
        return RunAsync(async () =>
        {
            await execute(selections, action);
            if (!_token.IsCancellationRequested)
                await ShowRootAsync(await _openLibrary(), local: true, preservePosition: true);
        }, "Не удалось выполнить действие");
    }

    private void ToggleChecked(TreeRow row)
    {
        if (!_checkedRows.Add(row)) _checkedRows.Remove(row);
        UpdateActions();
    }
    private readonly TrackListView<TreeRow, LibraryTreeItem> _tree;
    private readonly Func<Task<TrackFolderSource?>> _pickFolder;
    private readonly Func<Task<TrackFolderSource>> _openLibrary;
    private readonly Func<TrackLibrarySelection, bool, Task<int>> _import;
    private readonly Func<TrackFile, CancellationToken, Task<TrackMetadata>> _readMetadata;
    private readonly Func<TrackLibrarySelection, Task<int>> _remove;
    private readonly CancellationTokenSource _session;
    private readonly CancellationToken _token;
    private readonly List<TreeRow> _rows = [];
    private readonly Label _message = MixerStyle.Label("", 11, MixerColor.Muted);
    private readonly Label _heading = MixerStyle.Label("Медиатека", MixerStyle.PhoneFont(23, 20), bold: true);
    private readonly Button _pick = MixerStyle.Button("Открыть папку", icon: "player_folder.png");
    private readonly Button _edit = MixerStyle.Button("Редактирование", icon: "player_edit.png");
    private readonly Button _catalogModeButton = MixerStyle.Button("Композиции");
    private readonly ContentView _catalogHost = new() { IsVisible = false };
    private CatalogBrowserView? _catalogBrowser;
    private bool _catalogMode;
#if LAVPULSE_FIVE_ZONE_UI
    private ScrollView? _railNavigation;
    private Button[] _railModes = [];
    private bool _useRailNavigation;
#if LAVPULSE_OWNED_WORKSPACE
    private Action<ContentView?, ContentView?>? _setWorkspaceRails;
    internal void SetWorkspaceRails(ContentView? navigation, ContentView? actions) =>
        _setWorkspaceRails?.Invoke(navigation, actions);
#endif
#endif
    private readonly Button _back = MixerStyle.Button("Назад", primary: true);
    private readonly TapGestureRecognizer _outsideSwipe = new();
    private LibraryTreeItem? _revealed;
    private bool _local;
    private bool _busy;
    private bool _closed;
    private double _scrollOffset;

    public TrackLibraryPanel(Func<Task<TrackFolderSource?>> pickFolder,
        Func<Task<TrackFolderSource>> openLibrary, Func<TrackLibrarySelection, bool, Task<int>> import,
        Func<TrackFile, CancellationToken, Task<TrackMetadata>> readMetadata,
        Func<TrackLibrarySelection, CancellationToken, Task<IReadOnlyList<TrackFile>>> listScanTracks,
        Func<TrackFile, bool, CancellationToken, Task<bool>> scanTrack, Func<TrackFile, bool> hasAnalysis,
        int computeBudget, Func<TrackLibrarySelection, Task<int>> remove,
        Action close, CancellationToken lifetime,
        Func<TrackFile, CancellationToken, ValueTask<long?>>? readLocalStorageSize = null,
        int scanReturnSeconds = PlayerSettings.DefaultScanReturnSeconds,
        Func<(int Limit, Task? Changed)>? analysisParallelismSnapshot = null)
    {
        _pickFolder = pickFolder;
        _openLibrary = openLibrary;
        _import = import;
        _readMetadata = readMetadata;
        _readLocalStorageSize = readLocalStorageSize;
        _listScanTracks = listScanTracks;
        _scanTrack = scanTrack;
        _hasAnalysis = hasAnalysis;
        _analysisParallelism = analysisParallelismSnapshot ??
            (() => (PlayerSettings.ResolveOrdinaryComputeBudget(computeBudget), null));
        _scanReturnSeconds = Math.Clamp(scanReturnSeconds, 0, PlayerSettings.MaximumScanReturnSeconds);
        _remove = remove;
        _session = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _token = _session.Token;

        _back.Clicked += (_, _) =>
        {
#if LAVPULSE_OWNED_WORKSPACE
            if (ManagedImportBackRequested is { } back) { back(); return; }
#endif
            if (!TryNavigateBack()) close();
        };
        _pick.Clicked += async (_, _) =>
        {
#if LAVPULSE_OWNED_WORKSPACE
            if (ManagedImportRequested is { } request)
            {
                TrackFolderSource? picked = null;
                if (!CanNavigateImport) return;
                await RunAsync(async () => { picked = await _pickFolder(); }, "Не удалось открыть папку");
                if (picked is not null && !_closed && !_token.IsCancellationRequested)
                    await request(picked);
                return;
            }
#endif
            await RunAsync(PickAsync, "Не удалось открыть папку");
        };
        _edit.Clicked += (_, _) => SetEditing(!_editing);
        _catalogModeButton.Clicked += async (_, _) => await RunAsync(ToggleCatalogAsync, "Не удалось открыть композиции");
        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        _heading.VerticalOptions = LayoutOptions.Center;
        SemanticProperties.SetHeadingLevel(_heading, SemanticHeadingLevel.Level1);
#if WINDOWS
        _heading.IsVisible=false;
#endif
        header.Add(_heading);
        header.IsVisible = _heading.IsVisible;
        // Editing belongs to the list, independent of the global library actions.
        _editToolbar = new ListEditToolbar(true, () => SetEditing(false), ExecuteSelectionActionAsync);
        _edit.HorizontalOptions = LayoutOptions.End;
#if LAVPULSE_NEXT_SHARED_UI
        var actions = new VerticalStackLayout { Spacing = 5, Children = { CreateLibraryQueryBar(), _editToolbar } };
#else
        var actions = new Grid { Children = { _edit, _editToolbar } };
#endif

        _message.MaxLines = 2;
        _message.LineBreakMode = LineBreakMode.TailTruncation;
        _message.VerticalOptions = LayoutOptions.Center;
        _message.IsVisible = false;
        _message.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Label.Text)) _message.IsVisible = !string.IsNullOrWhiteSpace(_message.Text);
        };
        var footer = new VerticalStackLayout { Spacing = 6, Children = { _message, _back } };
        _scanActions = CreateScanActions();
        _scanPanel = CreateScanPanel();
        var operations = new Grid
        {
            RowSpacing = 5,
            ColumnSpacing = 6,
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)]
        };
        MixerStyle.StyleMenuOption(_catalogModeButton);
        operations.Add(_pick);
        operations.Add(_catalogModeButton, 1);
        operations.Add(_scanActions, row: 1);
        Grid.SetColumnSpan(_scanActions, 2);

        _tree = new TrackListView<TreeRow, LibraryTreeItem>(() => new LibraryTreeItem(this),
            (view, item, _) => view.Bind(item), ReleaseRow);
        _tree.Scrolled += (_, args) =>
        {
            double previous = _scrollOffset;
            if (args.ScrollY != previous) DismissDeleteAction();
            _scrollOffset = Math.Max(0, args.ScrollY);
            if (!_busy && _scrollOffset < previous && _tree.EndPadding > 0)
                KeepScrollOffset(_rows.Count);
        };
        _outsideSwipe.Tapped += (_, args) =>
        {
            if (_revealed is { } row && args.GetPosition(row) is { } point &&
                (point.X < 0 || point.X >= row.Width || point.Y < 0 || point.Y >= row.Height))
                DismissDeleteAction();
        };
        var layout = new Grid
        {
            RowSpacing = 8,
            ColumnDefinitions = [new(0), new(GridLength.Star), new(0)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)]
        };
        layout.Add(header, 1, 0);
        var operationScroll = new ScrollView { Content = operations, VerticalScrollBarVisibility = ScrollBarVisibility.Default };
        // Inline operations are short and use their natural height. In the
        // sidebar the same controls get an independent bounded viewport.
        layout.Add(operationScroll, 1, 1);
        layout.Add(actions, 1, 2);
        layout.Add(new Grid { Children = { _tree, _scanPanel, _catalogHost } }, 1, 3);
        layout.Add(footer, 1, 4);
#if LAVPULSE_FIVE_ZONE_UI
        var railContent = new VerticalStackLayout { Spacing = 6 };
        _railModes = new[] { "Папки", "Композиции", "Все треки", "Исполнители" }
            .Select(label => MixerStyle.Button(label)).ToArray();
        for (int i = 0; i < _railModes.Length; i++)
        {
            int mode = i - 1;
            var button = _railModes[i];
            button.HorizontalOptions = LayoutOptions.Fill;
            button.LineBreakMode = LineBreakMode.WordWrap;
            button.Clicked += async (_, _) =>
            {
                if (_busy || _editing || !_local || _scanBatch is not null || _catalogBrowser?.IsBusy != false) return;
                await RunAsync(async () =>
                {
                    if (mode < 0)
                    {
                        if (_catalogMode) await ToggleCatalogAsync();
                    }
                    else
                    {
                        if (!_catalogMode) await ToggleCatalogAsync();
                        if (_catalogMode) _catalogBrowser?.SelectMode(mode);
                    }
                }, "Не удалось открыть раздел медиатеки");
            };
            railContent.Add(button);
        }
        _railNavigation = new ScrollView { Content = railContent, IsVisible = false };
        layout.Add(_railNavigation, 0, 2);
        Grid.SetRowSpan(_railNavigation, 2);
#endif
        var host = new Grid { Children = { layout } };
        bool wide = false;
        double pickFontSize = _pick.FontSize;
        var pickPadding = _pick.Padding;
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
        ContentView? externalNavigation = null, externalActions = null;
        bool movingRails = false;
#endif
        void UpdateLayout()
        {
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
            if (movingRails) return;
            bool external = externalNavigation is not null;
#else
            const bool external = false;
#endif
            var size = external ? new AdaptivePanelLayout(host.Width, 0) :
                PlayerView.FindPlayerFor(host)?.MeasurePanelLayout(host.Width, host.Height)
                ?? AdaptivePanelLayout.Measure(host.Width, host.Height);
            // A route may be committed before its first native measurement.
            // Still apply the external control arrangement when required.
            if (size.Width <= 0 && !external) return;
            bool nextWide = external || size.IsWide;
            bool shortWindow = AdaptivePanelLayout.IsShortLandscape(host.Width, host.Height);
            layout.RowSpacing = shortWindow ? 4 : 8;
            layout.ColumnDefinitions[0].Width = new GridLength(size.LeftColumnWidth(navigation: false));
            layout.ColumnDefinitions[2].Width = new GridLength(size.RightColumnWidth(navigation: false));
            layout.ColumnSpacing = size.ColumnSpacing;
            operationScroll.Margin = new Thickness(size.RailGutter, 0, 0, 0);
            operationScroll.MaximumHeightRequest = nextWide ? double.PositiveInfinity : Math.Max(44, host.Height * .42);
            _pick.FontSize = size.HasCompactRails ? 11 : pickFontSize;
            _pick.LineBreakMode = LineBreakMode.WordWrap;
            _pick.ContentLayout = new(size.HasCompactRails ? Button.ButtonContentLayout.ImagePosition.Top :
                Button.ButtonContentLayout.ImagePosition.Left, 3);
            _pick.Padding = size.HasCompactRails ? new Thickness(3, 4) : pickPadding;
            SetCompactScanActions(size.HasCompactRails);
#if LAVPULSE_FIVE_ZONE_UI
            if (_useRailNavigation != (external || size.IsThreeColumn))
            {
                _useRailNavigation = external || size.IsThreeColumn;
                UpdateRailNavigation();
            }
#endif
            if (wide == nextWide) return;
            wide = nextWide;
            // Move the existing controls without recreating the list, scan
            // session, current selection or expanded analysis mode menu.
            Grid.SetColumn(operationScroll, wide ? 2 : 1);
            Grid.SetRow(operationScroll, wide ? 2 : 1);
            Grid.SetRowSpan(operationScroll, wide ? 2 : 1);
            layout.RowDefinitions[1].Height = wide ? new GridLength(0) : GridLength.Auto;
            operations.ColumnDefinitions[1].Width = wide ? new GridLength(0) : GridLength.Star;
            operations.ColumnSpacing = wide ? 0 : 6;
            if (wide) operations.RowDefinitions.Add(new(GridLength.Auto));
            Grid.SetColumn(_catalogModeButton, wide || _catalogMode ? 0 : 1);
            Grid.SetColumnSpan(_catalogModeButton, !wide && _catalogMode ? 2 : 1);
            Grid.SetRow(_catalogModeButton, wide ? 1 : 0);
            Grid.SetRow(_scanActions, wide ? 2 : 1);
            if (!wide) operations.RowDefinitions.RemoveAt(2);
        }
        host.SizeChanged += (_, _) => UpdateLayout();
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
        _setWorkspaceRails = (navigationHost, actionsHost) =>
        {
            if ((navigationHost is null) != (actionsHost is null))
                throw new ArgumentException("Both workspace rails must be supplied together.");
            if (ReferenceEquals(externalNavigation, navigationHost) &&
                ReferenceEquals(externalActions, actionsHost)) return;
            if (navigationHost is not null &&
                (navigationHost.Content is not null || actionsHost!.Content is not null))
                throw new InvalidOperationException("The workspace rails are already occupied.");
            movingRails = true;
            try
            {
                if (externalNavigation is not null)
                {
                    externalNavigation.Content = null;
                    externalActions!.Content = null;
                    layout.Add(_railNavigation!, 0, 2);
                    Grid.SetRowSpan(_railNavigation!, 2);
                    layout.Add(operationScroll, wide ? 2 : 1, wide ? 2 : 1);
                    Grid.SetRowSpan(operationScroll, wide ? 2 : 1);
                }
                externalNavigation = navigationHost;
                externalActions = actionsHost;
                if (navigationHost is not null)
                {
                    layout.Children.Remove(_railNavigation!);
                    layout.Children.Remove(operationScroll);
                    navigationHost.Content = _railNavigation;
                    actionsHost!.Content = operationScroll;
                }
            }
            finally { movingRails = false; }
            UpdateLayout();
        };
#endif
        Content = host;
        UpdateActions();
    }

    public Task InitializeAsync() => RunAsync(OpenLibraryAsync, "Не удалось открыть медиатеку");

    public event Action? ImportFolderOpened;
    public event Action<TrackFolderSource>? ImportFolderClosed;

    public bool TryNavigateBack() => TryCloseEditing() || TryReturnToSavedLibrary();

    public bool TryReturnToSavedLibrary()
    {
        if (_catalogMode)
        {
            if (!_busy && _catalogBrowser?.IsBusy != true) _ = RunAsync(ToggleCatalogAsync, "Не удалось открыть папки");
            return true;
        }
        if (_local || _rows.Count == 0) return false;
        if (_busy) return true;
        var root = _rows[0].Folders[0];
        _ = RunAsync(async () =>
        {
            await OpenLibraryAsync();
            _token.ThrowIfCancellationRequested();
            ImportFolderClosed?.Invoke(root);
        }, "Не удалось открыть медиатеку");
        return true;
    }

    public bool TryReopenImportFolder(TrackFolderSource root)
    {
        if (!_local || _busy || _closed || _token.IsCancellationRequested) return false;
        _ = ReopenImportFolderAsync(root);
        return true;
    }

    /// <summary>Reopens a prior import folder and reports successful completion, not just admission.</summary>
    public async Task<bool> ReopenImportFolderAsync(TrackFolderSource root)
    {
        if (!_local || _busy || _closed || _token.IsCancellationRequested) return false;
        bool opened = false;
        await RunAsync(async () =>
        {
            await OpenImportRootAsync(root);
            _token.ThrowIfCancellationRequested();
            opened = true;
        }, "Не удалось открыть папку");
        return opened && !_closed && !_token.IsCancellationRequested;
    }

    public void Cancel()
    {
        if (_closed) return;
        _closed = true;
        List<Exception>? failures = null;
        void Release(Action step)
        {
            try { step(); }
            catch (Exception failure) { (failures ??= []).Add(failure); }
        }

        // Cancellation callbacks and native visual cleanup can fail. Every
        // independent cleanup still runs, including disposal of the linked CTS.
        Release(_session.Cancel);
#if LAVPULSE_NEXT_SHARED_UI
        Release(RetireLibraryQuery);
#endif
        Release(_metadataCache.Clear);
        Release(() => _catalogBrowser?.RetireCatalog());
        _catalogBrowser = null;
        Release(() => _catalogHost.Content = null);
        Release(ResetFolderSizes);
        Release(ResetEditing);
        _checkedRows.Clear();
        _selected = null;
        _savedFolders = null;
        _folderPageState = null;
        _restoreFolderOffset = null;
        _rows.Clear();
        _expanded.Clear();
        _listings.Clear();
        BackgroundScanRequested = null;
        SelectionActionRequested = null;
        ImportFolderOpened = null;
        ImportFolderClosed = null;
        _listActions = null;
        _swipeAction = null;
#if LAVPULSE_OWNED_WORKSPACE
        ManagedImportRequested = null;
        ManagedImportBackRequested = null;
#endif
        Release(ClearScanRows);
        ScanAnimationChanged = null;
        Release(() => _tree.SetItems([]));
        Release(_session.Dispose);
        if (failures is not null) throw new AggregateException("Library screen retirement failed.", failures);
    }

    private Task ImportItemAsync(TreeRow row, bool addToQueue)
    {
        if (!addToQueue && _local) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var selection = SelectionFor(row);
            _message.Text = addToQueue && _local ? "Добавление в очередь…" : "Импорт аудиофайлов…";
            int count = await _import(selection, addToQueue);
            _token.ThrowIfCancellationRequested();
            _message.Text = addToQueue
                ? count > 0 ? $"Добавлено в очередь: {count}" : "Новых треков для добавления нет."
                : count > 0 ? $"Сохранено в медиатеке: {count}" : "Новых треков для импорта нет.";
        }, addToQueue ? "Не удалось добавить треки" : "Не удалось импортировать треки");
    }

    private bool CanRemove(TreeRow? row) => _local && row is not null && (row.File is not null || row.Folders.Length > 1);

    private async Task RemoveItemAsync(LibraryTreeItem view, TreeRow row)
    {
        if (!CanRemove(row) || (!_editing && !ReferenceEquals(_revealed, view))) return;
        await RunAsync(async () =>
        {
            int count = await _remove(SelectionFor(row));
            if (count == 0 || _token.IsCancellationRequested) return;
            await ShowRootAsync(await _openLibrary(), local: true, preservePosition: true);
            _message.Text = $"Удалено из медиатеки: {count}";
        }, "Не удалось удалить из медиатеки");
    }

    private void RevealDelete(LibraryTreeItem view)
    {
        if (ReferenceEquals(view, _revealed)) return;
        DismissDeleteAction();
        _revealed = view;
        GestureRecognizers.Add(_outsideSwipe);
        view.SetDeleteReveal(1);
    }

    private bool DismissDeleteAction()
    {
        bool revealed=false;
        foreach (var realized in _tree.RealizedRows)
        { revealed|=realized.HasRevealedSwipe;realized.ResetSwipe(); }
        if (_revealed is not { } row) return revealed;
        _revealed = null;
        GestureRecognizers.Remove(_outsideSwipe);
        row.SetDeleteReveal(0);
        return true;
    }

    private void ReleaseRow(LibraryTreeItem row)
    {
        if (ReferenceEquals(_revealed, row)) DismissDeleteAction();
        row.Bind(null);
    }

    private void SetEditing(bool editing)
    {
        if (!_local || _busy) return;
        DismissDeleteAction();
        _editing = editing;
        _checkedRows.Clear();
        UpdateActions();
    }

    public void ResetEditing()
    {
        DismissDeleteAction();
        if (!_editing) return;
        _editing = false;
        _checkedRows.Clear();
        if (!_closed) UpdateActions();
    }

    public bool TryCloseEditing()
    {
        if (DismissDeleteAction()) return true;
        if (!_editing || _busy) return false;
        SetEditing(false);
        return true;
    }

    private async Task RunAsync(Func<Task> action, string error)
    {
        if (_closed || _busy || _token.IsCancellationRequested) return;
        DismissDeleteAction();
        _busy = true;
        UpdateActions();
        try { await action(); }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed && !_token.IsCancellationRequested) _message.Text = $"{error}. {ex.Message}";
            else System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            _busy = false;
            if (!_token.IsCancellationRequested) UpdateActions();
        }
    }

#if LAVPULSE_FIVE_ZONE_UI
    private void UpdateRailNavigation()
    {
        bool available = _catalogBrowser is not null && _local && _scanBatch is null;
        if (_railNavigation is not null) _railNavigation.IsVisible = _useRailNavigation && available;
        _catalogModeButton.IsVisible = !_useRailNavigation && available;
        _catalogBrowser?.UseExternalNavigation(_useRailNavigation);
        int selected = _catalogMode ? (_catalogBrowser?.ModeIndex ?? 0) + 1 : 0;
        for (int i = 0; i < _railModes.Length; i++)
        {
            var button = _railModes[i];
            button.IsEnabled = !_busy && !_editing;
            MixerStyle.UseColor(button, BackgroundColorProperty, i == selected ? MixerColor.Selected : MixerColor.Button);
            SemanticProperties.SetDescription(button, button.Text + (i == selected ? " (выбрано)" : ""));
        }
    }
#endif

    private void UpdateActions()
    {
        _pick.IsEnabled = _edit.IsEnabled = !_busy;
#if LAVPULSE_OWNED_WORKSPACE
        if (ManagedImportRequested is not null)
        {
            _pick.IsEnabled = CanNavigateImport;
#if LAVPULSE_NEXT_SHARED_UI
            _listQuery.IsEnabled = !_busy;
#endif
        }
#endif
        _catalogModeButton.IsVisible = _catalogBrowser is not null && _local && _scanBatch is null;
        _catalogModeButton.IsEnabled = !_busy && !_editing;
        _catalogModeButton.Text = _catalogMode ? "Папки" : "Композиции";
#if LAVPULSE_FIVE_ZONE_UI
        UpdateRailNavigation();
#endif
        _pick.IsVisible = _scanBatch is null && !_catalogMode;
        if (Grid.GetRow(_catalogModeButton) == 0)
        {
            Grid.SetColumn(_catalogModeButton, _catalogMode ? 0 : 1);
            Grid.SetColumnSpan(_catalogModeButton, _catalogMode ? 2 : 1);
        }
#if LAVPULSE_NEXT_SHARED_UI
        _listQuery.IsVisible = _scanBatch is null && !_catalogMode;
#endif
        _edit.IsVisible = !_catalogMode && _scanBatch is null && _local && _selected is not null && !_editing;
        _back.Text = _editing ? "Готово" : "Назад";
        _back.IsEnabled = !_busy;
        _back.IsVisible = _scanBatch is null;
        _editToolbar.Update(_editing && _scanBatch is null, _busy, _checkedRows.Count,
            _checkedRows.Count == 1 && _checkedRows.First().File is not null, _checkedRows.Count == 1,
            SelectionActionRequested is not null);
        MixerStyle.SetListEditButton(_edit, _editing);
        if (!_editing) _edit.Text = "Редактировать";
        _scanActions.IsVisible = !_catalogMode && _local && _scanBatch is null;
        _scanActions.IsEnabled = !_busy && _selected is not null;
        UpdateScanModeDescription();
        foreach (var view in _tree.RealizedRows) view.UpdateRow();
    }
}

