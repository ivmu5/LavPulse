#if LAVPULSE_NEXT_SHARED_UI
using Laveyana.Audio.Playback;
using Laveyana.Maui.UI.Lists;
using System.Threading;

namespace Laveyana.LavPulse.Controls;

public sealed partial class TrackLibraryPanel
{
    private TrackListQueryBar<LibraryQueryRow> _listQuery = null!;
    private LibraryQueryRow[] _queryRows = [];
    private int[] _queryParents = [];
    private TreeRow[]? _searchForest;
    private CancellationTokenSource? _indexLoad;
    private bool _queryUsesForest;
    private Func<TrackFile, TrackDisplayMetadata?>? _searchMetadata;

    /// <summary>Supplies stored title and artist values without loading artwork.</summary>
    public void ConfigureSearchMetadata(Func<TrackFile, TrackDisplayMetadata?> read) => _searchMetadata = read;

    private sealed record LibraryQueryRow(TreeRow Item, int Index, string Name, string Folder, string? Title, string? Artist, string? Album);

    private View CreateLibraryQueryBar()
    {
        var builder = new UiListQueryBuilder<LibraryQueryRow>()
            .SearchBy("file", row => row.Name).SearchBy("folder", row => row.Folder)
            .SearchBy("title", row => row.Title).SearchBy("artist", row => row.Artist).SearchBy("album", row => row.Album)
            .SortBy("file", row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .SortBy("title", row => row.Title ?? row.Name, StringComparer.CurrentCultureIgnoreCase)
            .SortBy("artist", row => row.Artist, StringComparer.CurrentCultureIgnoreCase)
            .SortBy("album", row => row.Album, StringComparer.CurrentCultureIgnoreCase)
            .SortBy("size", row => row.Item.File?.SizeBytes);
        var bar = _listQuery = new("library-folders", builder,
            [("file", "Имя файла"), ("folder", "Папка"), ("title", "Название"), ("artist", "Исполнитель"), ("album", "Альбом")],
            [("file", "Имя файла или папки"), ("title", "Название"), ("artist", "Исполнитель"), ("album", "Альбом"), ("size", "Размер файла")], _edit);
        bar.Results += results =>
        {
            if (_token.IsCancellationRequested) return;
            if (bar.IsFiltered && _searchForest is null)
            {
                if (_indexLoad is null && _rows.Count > 0) _ = LoadSearchForestAsync(_rows[0]);
                return;
            }
            if (!bar.IsFiltered) _indexLoad?.Cancel();
            if (!bar.IsFiltered && _queryUsesForest)
            {
                PublishQueriedTree();
                return;
            }
            if (!bar.IsProjected)
            {
                _tree.SetItems(_rows, hierarchyParents: _queryParents);
                RestoreFolderScroll();
                return;
            }
            var indices = ListQueryTree.Project(_queryParents, results.Select(row => row.Index), _ => true);
            var rows = indices.Select(index => _queryRows[index].Item).ToArray();
            _tree.SetEndPadding(0);
            _tree.SetItems(rows, bar.IsFiltered ? "По запросу ничего не найдено" : "", TrackListLayout.ParentIndexes(rows.Select(row => row.Depth).ToArray()));
            RestoreFolderScroll();
        };
        return bar;
    }

    private void PublishQueriedTree()
    {
        _queryUsesForest = _listQuery.IsFiltered && _searchForest is not null;
        IReadOnlyList<TreeRow> source = _queryUsesForest ? _searchForest! : _rows;
        _queryParents = TrackListLayout.ParentIndexes(source.Select(row => row.Depth).ToArray());
        _queryRows = source.Select((item, index) =>
        {
            string name = item.File?.Name ?? item.Folders[^1].Name;
            var metadata = item.File is { } file ? _metadataCache.Get(file) : null;
            var stored = item.File is { } media ? _searchMetadata?.Invoke(media) : null;
            return new LibraryQueryRow(item, index, name, item.Folders[^1].Name,
                stored?.Title ?? metadata?.Title, stored?.Artist ?? metadata?.Artist, metadata?.Album);
        }).ToArray();
        _listQuery.SetSource(_queryRows);
    }

    private void ResetSearchForest()
    {
        var pending = _indexLoad;
        _indexLoad = null;
        _searchForest = null;
        pending?.Cancel();
    }

    private void RetireLibraryQuery()
    {
        // Detach results and source before cancelling the forest worker. A
        // provider can finish after cancellation, but cannot republish its data.
        _queryRows = [];
        _queryParents = [];
        _queryUsesForest = false;
        _searchMetadata = null;
        try { _listQuery.Retire(); }
        finally { ResetSearchForest(); }
    }

    private async Task LoadSearchForestAsync(TreeRow root)
    {
        using var load = CancellationTokenSource.CreateLinkedTokenSource(_token);
        _indexLoad = load;
        var listings = new Dictionary<string, TrackFolder>(_listings, StringComparer.Ordinal);
        var visible = _rows.GroupBy(RowKey).ToDictionary(group => group.Key, group => group.First());
        try
        {
            var indexed = await Task.Run(() => ReadForestAsync(root, listings, visible, load.Token), load.Token);
            if (load.IsCancellationRequested || !ReferenceEquals(load, _indexLoad)) return;
            _searchForest = indexed;
            if (_listQuery.IsFiltered) PublishQueriedTree();
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_token.IsCancellationRequested || !ReferenceEquals(load, _indexLoad)) return;
            _message.Text = $"Не удалось прочитать все папки. {ex.Message}";
            _searchForest = _rows.ToArray();
            if (_listQuery.IsFiltered) PublishQueriedTree();
        }
        finally { if (ReferenceEquals(load, _indexLoad)) _indexLoad = null; }
    }

    private static async Task<TreeRow[]> ReadForestAsync(TreeRow root, Dictionary<string, TrackFolder> listings,
        Dictionary<(string Folder, string? Path, string? Name), TreeRow> visible, CancellationToken token)
    {
        var rows = new List<TreeRow>();
        var pending = new Stack<TreeRow>();
        pending.Push(root);
        while (pending.TryPop(out var row))
        {
            token.ThrowIfCancellationRequested();
            rows.Add(visible.GetValueOrDefault(RowKey(row), row));
            if (row.File is not null) continue;
            var folder = row.Folders[^1];
            if (!listings.TryGetValue(folder.Id, out var listing))
                listings.Add(folder.Id, listing = await folder.ReadAsync(token).ConfigureAwait(false));
            foreach (var file in listing.Files.Reverse()) pending.Push(new(row.Folders, file));
            foreach (var child in listing.Children.Reverse())
                if (!row.Folders.Any(ancestor => ancestor.Id == child.Id))
                    pending.Push(new([.. row.Folders, child], null) { Expanded = true });
        }
        return rows.ToArray();
    }

    private static (string Folder, string? Path, string? Name) RowKey(TreeRow row) =>
        (row.Folders[^1].Id, row.File?.LocalPath, row.File?.Name);

    internal bool TryUnfocusSearch() => _catalogMode ? _catalogBrowser?.TryUnfocusSearch() == true : _listQuery.TryUnfocus();
}
#endif
