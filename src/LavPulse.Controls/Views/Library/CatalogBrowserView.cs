using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class CatalogBrowserView : Grid
{
    private readonly Func<CancellationToken, Task<CatalogTreeNode[]>> _load;
    private readonly Func<TrackFile, Task> _edit, _add, _play;
    private readonly CancellationToken _token;
    private readonly bool _readOnly;
    private readonly bool _profileMode;
    private readonly Func<TrackFile, Task>? _menu;
    private readonly Func<ArtistCreditDraft, Task>? _openArtist;
    private readonly TrackListView<VisibleRow, CatalogRow> _list;
    private readonly HashSet<Guid> _expanded = [];
    private readonly Button _mode = MixerStyle.Button("Композиции ▾");
    private int _modeIndex;
#if LAVPULSE_FIVE_ZONE_UI
    internal int ModeIndex => _modeIndex;
    internal void UseExternalNavigation(bool enabled) => _mode.IsVisible = !_profileMode && !enabled;
    internal void SelectMode(int index)
    {
        if (index is < 0 or > 2 || index == _modeIndex || IsBusy || _token.IsCancellationRequested) return;
        _modeIndex = index;
        _mode.Text = (index switch { 0 => "Композиции", 1 => "Все треки", _ => "Исполнители" }) + " ▾";
        Publish();
    }
#endif
    private readonly Label _status = MixerStyle.Label("", 12, MixerColor.Muted);
    private CatalogTreeNode[] _roots = [];
    public bool IsBusy { get; private set; }

    private Func<TrackFile, bool>? _readMixRhythm;
    internal bool IsMixRhythmActive => !_token.IsCancellationRequested;

    internal void ConfigureMixRhythm(Func<TrackFile, bool>? read)
    {
        _readMixRhythm = read;
        RefreshMixRhythm();
    }

    internal void RefreshMixRhythm()
    {
        if (_token.IsCancellationRequested) return;
        for (Element? element = this; element is VisualElement visual; element = visual.Parent)
            if (!visual.IsVisible) return;
        foreach (var row in _list.RealizedRows)
            row.RefreshMixRhythm();
    }

    private sealed record VisibleRow(CatalogTreeNode Node, int Depth, bool Expanded);

    public CatalogBrowserView(Func<CancellationToken, Task<CatalogTreeNode[]>> load,
        Func<TrackFile, Task> edit, Func<TrackFile, Task> add, Func<TrackFile, Task> play, CancellationToken token,
        bool profileMode = false, bool readOnly = false, Func<TrackFile, Task>? menu = null,
        Func<ArtistCreditDraft, Task>? openArtist = null, View? queryAction = null)
    {
        _load = load; _edit = edit; _add = add; _play = play; _token = token;
        _readOnly = readOnly; _profileMode = profileMode; _menu = menu; _openArtist = openArtist;
        RowSpacing = 6;
        string[] modes = ["Композиции", "Все треки", "Исполнители"];
        _list = new TrackListView<VisibleRow, CatalogRow>(() => new CatalogRow(this), (row, item, _) => row.Bind(item), row => row.Bind(null));
        if (!profileMode) AddHeader(_mode);
#if LAVPULSE_NEXT_SHARED_UI
        AddHeader(CreateCatalogueQueries(profileMode, queryAction));
#else
        if (queryAction is not null) AddHeader(queryAction);
#endif
        this.Add(_list, row: RowDefinitions.Count);
        RowDefinitions.Add(new(GridLength.Star));
        AddHeader(_status);
        _status.IsVisible = false;
        _mode.Clicked += async (_, _) =>
        {
            var choice = await PlayerView.ChooseDropdownAsync(_mode, "Вид каталога",
                modes.Select((mode, i) => new ActionMenuOption(i.ToString(), mode, Selected: i == _modeIndex)).ToArray());
            if (!int.TryParse(choice, out int index) || index == _modeIndex || _token.IsCancellationRequested) return;
            _modeIndex = index;
            _mode.Text = modes[index] + " ▾";
            Publish();
        };

        void AddHeader(View view)
        {
            this.Add(view, row: RowDefinitions.Count);
            RowDefinitions.Add(new(GridLength.Auto));
        }
    }

    private int _reloadGeneration;

    public async Task ReloadAsync()
    {
        int generation = ++_reloadGeneration;
        var roots = await _load(_token);
        _token.ThrowIfCancellationRequested();
        if (generation != _reloadGeneration) return;
        _roots = roots;
        Publish();
    }

    // This is final retirement, not the temporary folder/catalog mode switch.
    internal void RetireCatalog()
    {
        _reloadGeneration++;
        _roots = [];
        _expanded.Clear();
#if LAVPULSE_NEXT_SHARED_UI
        _queryRows = [];
        _queryParents = [];
        try { _listQuery.Retire(); }
        finally { _list.SetItems([]); }
#else
        _list.SetItems([]);
#endif
    }

    private CatalogTreeNode[] FlattenFiles()
    {
        var result = new List<CatalogTreeNode>();
        var pending = new Stack<CatalogTreeNode>(_roots.Reverse());
        while (pending.TryPop(out var node))
        {
            if (node.File is not null) result.Add(node with { Children = [] });
            foreach (var child in node.Children.Reverse()) pending.Push(child);
        }
        return result.OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void Publish()
    {
        if (_token.IsCancellationRequested) return;
        var files = _modeIndex == 0 ? null : FlattenFiles();
        var roots = files ?? _roots;
        if (_modeIndex == 2)
        {
            var all = files!;
            roots = all.SelectMany(n => n.Credits.Select(a => (Artist: a, Node: n)))
                .GroupBy(p => p.Artist.Id)
                .Select(g => new CatalogTreeNode(g.Key, g.First().Artist.Name, null, null, g.Select(p => p.Node).ToArray()))
                .OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var unknown = all.Where(n => n.Credits.Length == 0).ToArray();
            if (unknown.Length > 0) roots = [.. roots, new(Guid.Empty, "Неизвестный исполнитель", null, null, unknown)];
        }
#if LAVPULSE_NEXT_SHARED_UI
        QueryCatalogue(roots);
#else
        var rows = new List<VisibleRow>();
        var parents = new List<int>();
        var work = new Stack<(CatalogTreeNode Node, int Depth, int Parent)>();
        foreach (var root in roots.Reverse()) work.Push((root, 0, -1));
        while (work.TryPop(out var item))
        {
            int index = rows.Count;
            bool expanded = item.Node.Children.Length > 0 && _expanded.Contains(item.Node.Id);
            rows.Add(new(item.Node, item.Depth, expanded)); parents.Add(item.Parent);
            if (expanded)
                foreach (var child in item.Node.Children.Reverse()) work.Push((child, item.Depth + 1, index));
        }
        _list.SetItems(rows, "Нет треков", parents.ToArray());
#endif
        SetStatus(_profileMode ? "" : $"{roots.Length} групп · {files?.Length ?? CountFiles(roots)} аудиозаписей");

        static int CountFiles(CatalogTreeNode[] nodes)
        {
            int count = 0;
            var pending = new Stack<CatalogTreeNode>(nodes);
            while (pending.TryPop(out var node))
            {
                if (node.File is not null) count++;
                foreach (var child in node.Children) pending.Push(child);
            }
            return count;
        }
    }

    private void Toggle(VisibleRow row)
    {
        if (IsBusy || row.Node.Children.Length == 0) return;
#if LAVPULSE_NEXT_SHARED_UI
        if (_listQuery.IsFiltered) return;
#endif
        if (!_expanded.Add(row.Node.Id)) _expanded.Remove(row.Node.Id);
#if LAVPULSE_NEXT_SHARED_UI
        _listQuery.Reapply();
#else
        Publish();
#endif
    }

    private async Task ExecuteAsync(VisibleRow row, Func<TrackFile, Task> action, bool reload)
    {
        if (IsBusy || _token.IsCancellationRequested || row.Node.File is not { } file) return;
        IsBusy = true; _mode.IsEnabled = false;
        try
        {
            await action(file);
            if (reload && !_token.IsCancellationRequested) await ReloadAsync();
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally { IsBusy = false; _mode.IsEnabled = true; }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        _status.IsVisible = text.Length > 0;
    }

    private sealed class CatalogRow : TrackListRow
    {
        private readonly CatalogBrowserView _owner;
        private readonly Button _expand = MixerStyle.Button("");
        private readonly Label _title = MixerStyle.RoleLabel("", MixerTextRole.ListTitle);
        private readonly Label _detail = MixerStyle.RoleLabel("", MixerTextRole.Hint);
        private readonly ImageButton _play = MixerStyle.IconButton("player_play.png", 34);
        private readonly ImageButton _add = MixerStyle.IconButton("player_queue_add.png", 34);
        private readonly ImageButton _edit = MixerStyle.IconButton("player_edit.png", 34);
        private readonly Button _menuButton = MixerStyle.Button("⋯");
        private VisibleRow? _row;

        public CatalogRow(CatalogBrowserView owner)
        {
            _owner = owner;
            _expand.WidthRequest = 34; _expand.MinimumHeightRequest = 32; _expand.Padding = 0;
            AddLeading(_expand);
            _title.MaxLines = _detail.MaxLines = 1;
            _title.LineBreakMode = _detail.LineBreakMode = LineBreakMode.TailTruncation;
            SetDetails(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Spacing = 2, Children = { _title, _detail } });
            SetActionWidth(GridLength.Auto);
            SetActions(new HorizontalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children = { _play, _add, _edit, _menuButton } });
            SemanticProperties.SetDescription(_play, "Воспроизвести");
            SemanticProperties.SetDescription(_add, "В очередь");
            SemanticProperties.SetDescription(_edit, "Редактировать трек");
            _menuButton.WidthRequest = 34; _menuButton.Padding = 0;
            SemanticProperties.SetDescription(_menuButton, "Действия трека или карточка исполнителя");
            _menuButton.Clicked += async (_, _) => await OpenMenuAsync();
            TokenContextGesture.Attach(TouchBody, OpenMenuAsync);
            _expand.Clicked += (_, _) => { if (_row is { } row) _owner.Toggle(row); };
            _play.Clicked += async (_, _) => { if (_row is { } row) await _owner.ExecuteAsync(row, _owner._play, false); };
            _add.Clicked += async (_, _) => { if (_row is { } row) await _owner.ExecuteAsync(row, _owner._add, false); };
            _edit.Clicked += async (_, _) => { if (_row is { } row) await _owner.ExecuteAsync(row, _owner._edit, true); };
        }

        private async Task OpenMenuAsync()
        {
            if (_owner.IsBusy || _row is not { } row) return;
            if (row.Node.File is not null && _owner._menu is { } menu)
                await _owner.ExecuteAsync(row, menu, !_owner._readOnly);
            else if (_owner._modeIndex == 2 && row.Depth == 0 && row.Node.Id != Guid.Empty &&
                _owner._openArtist is { } open)
                await open(new(row.Node.Title, ArtistId: row.Node.Id));
        }

        internal void RefreshMixRhythm() =>
            SetMixRhythm(_row?.Node.File is { } file && _owner._readMixRhythm?.Invoke(file) == true);

        public void Bind(VisibleRow? row)
        {
            _row = row;
            RefreshMixRhythm();
            if (row is null) return;
            var node = row.Node;
            Margin = new Thickness(Math.Min(row.Depth, MixerStyle.IsPhone ? 3 : 6) * 8, 0, 0, 0);
            _title.Text = node.Title;
            _detail.Text = (node.Artist ?? "") + (node.File is null && _owner._modeIndex == 0 ? " · Без оригинального аудио" : "") +
                (node.Children.Length > 0 ? $" · {node.Children.Length} версий" : "");
            bool hasChildren = node.Children.Length > 0;
            _expand.Text = row.Expanded ? "⌄" : "›";
            _expand.IsVisible = hasChildren;
            Body.ColumnDefinitions[0].Width = new GridLength(hasChildren ? 38 : 0);
            Body.ColumnSpacing = hasChildren ? 6 : 0;
            _play.IsVisible = !_owner._readOnly && node.File is not null;
            _add.IsVisible = _edit.IsVisible = _play.IsVisible && _owner._menu is null;
            _menuButton.IsVisible = node.File is not null && _owner._menu is not null ||
                _owner._modeIndex == 2 && row.Depth == 0 && node.Id != Guid.Empty && _owner._openArtist is not null;
            _menuButton.Text = _owner._readOnly ? "Открыть" : "⋯";
            _menuButton.WidthRequest = _owner._readOnly ? 82 : 34;
            MixerStyle.UseColor(this, BackgroundColorProperty, MixerColor.Card);
        }
    }
}

