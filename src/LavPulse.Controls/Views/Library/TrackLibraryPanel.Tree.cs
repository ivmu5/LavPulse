using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class TrackLibraryPanel
{
    private HashSet<string> _expanded = new(StringComparer.Ordinal);
    private Dictionary<string, TrackFolder> _listings = new(StringComparer.Ordinal);
    private readonly TrackMetadataCache _metadataCache = new();
    private TreeRow? _selected;
    private SavedFolders? _savedFolders;
    private double? _restoreFolderOffset;

    private sealed record SavedFolders(string[] Expanded, TreeRow? Selection, double ScrollY, string? Query);

    private async Task OpenLibraryAsync()
    {
        await ShowRootAsync(await _openLibrary(), local: true, restore: _savedFolders);
        _savedFolders = null;
    }

    private async Task PickAsync()
    {
        if (await _pickFolder() is not { } root) return;
        await OpenImportRootAsync(root);
        _token.ThrowIfCancellationRequested();
        ImportFolderOpened?.Invoke();
    }

    private async Task OpenImportRootAsync(TrackFolderSource root)
    {
        var saved = _local ? new SavedFolders([.. _expanded], _selected, _tree.ScrollY,
#if LAVPULSE_NEXT_SHARED_UI
            _listQuery.QueryText
#else
            null
#endif
            ) : _savedFolders;
        await ShowRootAsync(root, local: false);
        _savedFolders = saved;
    }

    private async Task ShowRootAsync(TrackFolderSource root, bool local, bool preservePosition = false, SavedFolders? restore = null)
    {
        var candidate = await PrepareRootAsync(root, local, preservePosition, restore, _token);
        _token.ThrowIfCancellationRequested();
        PublishRoot(candidate);
        if (!candidate.PreservePosition && _tree.ScrollY > 0)
        {
            try { await _tree.ScrollToAsync(0, 0, animated: false); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
    }

    private sealed record RootCandidate(TrackFolderSource Root, bool Local, bool PreservePosition,
        SavedFolders? Restore, PreparedLibraryTree Prepared, List<TreeRow> Rows, TreeRow Selection);

    private Task<RootCandidate> PrepareRootAsync(TrackFolderSource root, bool local,
        bool preservePosition, SavedFolders? restore, System.Threading.CancellationToken token)
    {
        var previous = restore?.Selection ?? (preservePosition ? _selected : null);
        preservePosition |= restore is not null;
        // Capture owner data before leaving the UI. The selected row's identity
        // (folder chain and TrackFile) is immutable; its flags are not read here.
        string[] expanded = restore is not null ? restore.Expanded.ToArray()
            : preservePosition ? _expanded.ToArray() : [root.Id];

        // Folder providers may complete synchronously. Build only detached data
        // on the worker, including the potentially large flattened row list.
        // PublishRoot still runs on the visual owner after cancellation checks.
        return Task.Run(async () =>
        {
            var prepared = await PreparedLibraryTree.ReadAsync(root, expanded, token).ConfigureAwait(false);
            var listing = prepared.Listings[root.Id];
            var row = new TreeRow([root], null) { Expanded = prepared.Expanded.Contains(root.Id) };
            var rows = new List<TreeRow> { row };
            if (row.Expanded)
                rows.AddRange(ExpandedRows(row, listing, prepared.Expanded, prepared.Listings, token));
            token.ThrowIfCancellationRequested();
            var selection = RestoreSelection(rows, previous) ?? row;
            token.ThrowIfCancellationRequested();
            return new RootCandidate(root, local, preservePosition, restore, prepared, rows, selection);
        }, token);
    }

    private void PublishRoot(RootCandidate candidate)
    {
        var (root, local, preservePosition, restore, prepared, rows, selection) = candidate;
        var listing = prepared.Listings[root.Id];
        // Commit on the owner with no asynchronous gap between replacing the
        // model and publishing the corresponding visual rows.
#if LAVPULSE_NEXT_SHARED_UI
        ResetSearchForest();
#endif
        ResetFolderSizes();
        _metadataCache.Clear();
        _expanded = prepared.Expanded;
        _listings = prepared.Listings;
        _restoreFolderOffset = restore?.ScrollY;
        if (!preservePosition)
        {
            _editing = false;
            _scrollOffset = 0;
            _tree.SetEndPadding(0);
        }

#if LAVPULSE_NEXT_SHARED_UI
        bool clearImportQuery = local && !_local && !preservePosition;
#endif
        _rows.Clear();
        _rows.AddRange(rows);
        _checkedRows.Clear();
        _local = local;
        _selected = selection;
        _selected.Selected = true;
        if (preservePosition && restore is null) KeepScrollOffset(_rows.Count);
#if LAVPULSE_NEXT_SHARED_UI
        if (restore is not null || !local || clearImportQuery) _listQuery.RestoreQueryText(restore?.Query);
#endif
        PublishTree();
        _ = ReadFolderSizesAsync(root, listing);
        _heading.Text = local ? "Медиатека" : "Импорт папки";
        _message.Text = listing is { Files.Count: 0, Children.Count: 0 } ? "Нет аудиофайлов MP3." : "";
    }

    private void RestoreFolderScroll()
    {
        if (_restoreFolderOffset is not { } offset) return;
        _restoreFolderOffset = null;
        var root = _rows.FirstOrDefault();
        _tree.Dispatcher.Dispatch(async () =>
        {
            if (_closed || !ReferenceEquals(root, _rows.FirstOrDefault())) return;
            double y = TrackListLayout.RestoreScrollOffset(offset, _tree.ContentHeight, _tree.Height);
            if (_tree.ScrollY != y)
            {
                try { await _tree.ScrollToAsync(0, y, animated: false); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
        });
    }

    private static TreeRow? RestoreSelection(List<TreeRow> rows, TreeRow? previous)
    {
        if (previous is null) return null;
        var match = rows.Find(row => row.Folders[^1].Id == previous.Folders[^1].Id &&
            row.File?.LocalPath == previous.File?.LocalPath && row.File?.Name == previous.File?.Name);
        return match ?? rows.FindLast(row => row.File is null &&
            previous.Folders.Any(folder => folder.Id == row.Folders[^1].Id));
    }

    private async Task SelectAsync(TreeRow row)
    {
        if (_closed || _token.IsCancellationRequested) return;
#if LAVPULSE_NEXT_SHARED_UI
        if (_listQuery.IsFiltered)
        {
            if (_selected is { } prior && prior != row) { prior.Selected = false; prior.Refresh(); }
            _selected = row;
            row.Selected = true;
            row.Refresh();
            _message.Text = "";
            return;
        }
#endif
        bool collapsePinned = row.File is null && row.Expanded && _tree.IsPinned(row);
        if (row.File is null)
        {
            var folder = row.Folders[^1];
            int index = _rows.IndexOf(row);
            if (index < 0) return;
            if (row.Expanded)
            {
                int end = index + 1;
                while (end < _rows.Count && _rows[end].Depth > row.Depth) end++;
                KeepScrollOffset(_rows.Count - (end - index - 1));
                _rows.RemoveRange(index + 1, end - index - 1);
                _expanded.Remove(folder.Id);
            }
            else
            {
                if (!_listings.TryGetValue(folder.Id, out var listing))
                {
                    var owner = _listings;
                    listing = await folder.ReadAsync(_token);
                    _token.ThrowIfCancellationRequested();
                    if (_closed || !ReferenceEquals(owner, _listings) || !_rows.Contains(row)) return;
                    _listings[folder.Id] = listing;
                }
                _token.ThrowIfCancellationRequested();
                _expanded.Add(folder.Id);
                _rows.InsertRange(index + 1, ExpandedRows(row, listing));
                if (_tree.EndPadding > 0) KeepScrollOffset(_rows.Count);
            }
            row.Expanded = !row.Expanded;
        }
        if (_selected is { } previous && previous != row)
        {
            previous.Selected = false;
            previous.Refresh();
        }
        _selected = row;
        row.Selected = true;
        row.Refresh();
        if (row.File is null) PublishTree();
        if (collapsePinned)
        {
            int index = _rows.IndexOf(row);
            if (index >= 0)
            {
                // Leave space above the collapsed row for other pinned ancestors.
                await _tree.ScrollToAsync(0, TrackListLayout.CollapseAnchor(index, _tree.Height), false);
                if (_closed || _token.IsCancellationRequested) return;
                _scrollOffset = Math.Max(0, _tree.ScrollY);
                KeepScrollOffset(_rows.Count);
            }
        }
        _message.Text = "";
    }

    private void KeepScrollOffset(int remainingRows)
    {
        // Keep the collapsed folder in place even if there are too few rows left below it.
        _tree.SetEndPadding(TrackListLayout.PaddingToKeepOffset(remainingRows, _scrollOffset, _tree.Height));
    }

    private IEnumerable<TreeRow> ExpandedRows(TreeRow row, TrackFolder listing) =>
        ExpandedRows(row, listing, _expanded, _listings);

    private static IEnumerable<TreeRow> ExpandedRows(TreeRow row, TrackFolder listing,
        HashSet<string> expanded, Dictionary<string, TrackFolder> listings,
        System.Threading.CancellationToken token = default)
    {
        foreach (var child in listing.Children)
        {
            token.ThrowIfCancellationRequested();
            if (row.Folders.Any(parent => parent.Id == child.Id)) continue;
            var visible = new TreeRow([.. row.Folders, child], null) { Expanded = expanded.Contains(child.Id) };
            yield return visible;
            if (visible.Expanded && listings.TryGetValue(child.Id, out var contents))
            {
                foreach (var descendant in ExpandedRows(visible, contents, expanded, listings, token)) yield return descendant;
            }
        }
        foreach (var file in listing.Files)
        {
            token.ThrowIfCancellationRequested();
            yield return new TreeRow(row.Folders, file);
        }
    }

    private TrackLibrarySelection SelectionFor(TreeRow row) => new(row.Folders, row.File, _local);

    private sealed class TreeRow(TrackFolderSource[] folders, TrackFile? file)
    {
        public TrackFolderSource[] Folders { get; } = folders;
        public TrackFile? File { get; } = file;
        public int Depth => Folders.Length - (File is null ? 1 : 0);
        public bool Expanded { get; set; }
        public bool Selected { get; set; }
        public event Action? Changed;
        public event Action? MetadataChanged;
        public void Refresh() => Changed?.Invoke();
        public void RefreshMetadata() => MetadataChanged?.Invoke();
    }
}
