#if LAVPULSE_NEXT_SHARED_UI
using Laveyana.Audio.Playback;
using Laveyana.Maui.UI.Lists;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class CatalogBrowserView
{
    private TrackListQueryBar<CatalogQueryRow> _listQuery = null!;
    private CatalogQueryRow[] _queryRows = [];
    private int[] _queryParents = [];

    private sealed record CatalogQueryRow(CatalogTreeNode Node, int Index, int Depth, int Parent);

    private View CreateCatalogueQueries(bool profileMode, View? action)
    {
        var builder = new UiListQueryBuilder<CatalogQueryRow>()
            .SearchBy("title", item => item.Node.Title)
            .SearchBy("artist", item => item.Node.Artist)
            .SearchBy("file", item => item.Node.File?.Name)
            .SortBy("title", item => item.Node.Title, StringComparer.CurrentCultureIgnoreCase)
            .SortBy("artist", item => item.Node.Artist, StringComparer.CurrentCultureIgnoreCase)
            .SortBy("file", item => item.Node.File?.Name, StringComparer.CurrentCultureIgnoreCase)
            .SortBy("size", item => item.Node.File?.SizeBytes);
        _listQuery = new(profileMode ? "artist-recordings" : "music-catalog", builder,
            [("title", "Название"), ("artist", "Исполнитель"), ("file", "Имя файла")],
            [("title", "Название"), ("artist", "Исполнитель"), ("file", "Имя файла"), ("size", "Размер файла")], action);
        _listQuery.Results += ApplyCatalogueQuery;
        return _listQuery;
    }

    private void QueryCatalogue(CatalogTreeNode[] roots)
    {
        var pending = new Stack<(CatalogTreeNode Node, int Depth, int Parent)>();
        foreach (var root in roots.Reverse()) pending.Push((root, 0, -1));
        var all = new List<CatalogQueryRow>();
        while (pending.TryPop(out var item))
        {
            int index = all.Count;
            all.Add(new(item.Node, index, item.Depth, item.Parent));
            foreach (var child in item.Node.Children.Reverse()) pending.Push((child, item.Depth + 1, index));
        }
        _queryRows = all.ToArray();
        _queryParents = _queryRows.Select(row => row.Parent).ToArray();
        _listQuery.SetSource(_queryRows);
    }

    private void ApplyCatalogueQuery(IReadOnlyList<CatalogQueryRow> results)
    {
        if (_token.IsCancellationRequested) return;
        var rows = ListQueryTree.Project(_queryParents, results.Select(row => row.Index),
            index => _listQuery.IsFiltered || _expanded.Contains(_queryRows[index].Node.Id));
        var visible = rows.Select(index =>
        {
            var item = _queryRows[index];
            return new VisibleRow(item.Node, item.Depth, item.Node.Children.Length != 0 &&
                (_listQuery.IsFiltered || _expanded.Contains(item.Node.Id)));
        }).ToArray();
        _list.SetItems(visible, _listQuery.IsFiltered ? "По запросу ничего не найдено" : "Нет треков",
            TrackListLayout.ParentIndexes(visible.Select(row => row.Depth).ToArray()));
    }

    internal bool TryUnfocusSearch() => _listQuery.TryUnfocus();
}
#endif
