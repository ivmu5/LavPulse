#if LAVPULSE_OWNED_WORKSPACE
using System.Threading;
using Laveyana.Audio.Playback;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse.Controls;

public sealed partial class TrackLibraryPanel
{
    public Func<TrackFolderSource, Task>? ManagedImportRequested { get; set; }
    public Action? ManagedImportBackRequested { get; set; }

    public bool CanNavigateImport => !_closed && !_busy && !_catalogMode && !_editing &&
        _scanBatch is null && !_token.IsCancellationRequested;
    public bool CanLeaveLibrary => !_busy && _scanBatch is null;
    public bool IsImportFolderOpen => !_local && _rows.Count != 0;

    // Transient UI states take precedence, but returning from an import root
    // must be performed by its navigation scope, not this legacy handler.
    public bool TryNavigateImportTransientBack()
    {
        if (_busy || _scanBatch is not null) return true;
        if (TryCloseEditing()) return true;
        return _catalogMode && TryReturnToSavedLibrary();
    }

    public async Task<IUiNavigationActivation> PrepareImportTransitionAsync(TrackFolderSource? folder,
        CancellationToken token)
    {
        if (!CanNavigateImport) throw new InvalidOperationException("The library is busy.");
        // The empty baseline is also valid after an initial saved-library read
        // failure. It allows a user to import a readable external folder.
        if (folder is null && !IsImportFolderOpen)
            return new EmptyImportActivation();

        var previous = CaptureImportState();
        _busy = true;
        try
        {
            DismissDeleteAction();
            UpdateActions();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_token, token);
            var saved = folder is not null && _local
                ? new SavedFolders([.. _expanded], _selected, _tree.ScrollY, CurrentImportQuery())
                : _savedFolders;
            var root = folder ?? await _openLibrary();
            linked.Token.ThrowIfCancellationRequested();
            var candidate = await PrepareRootAsync(root, folder is null, false,
                folder is null ? saved : null, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            return new ImportActivation(this, previous, candidate, folder is null ? null : saved);
        }
        catch
        {
            try { EndImportTransition(); }
            catch (Exception cleanup) { System.Diagnostics.Debug.WriteLine(cleanup); }
            throw;
        }
    }

    private string? CurrentImportQuery() =>
#if LAVPULSE_NEXT_SHARED_UI
        _listQuery.QueryText;
#else
        null;
#endif

    private sealed record ImportState(HashSet<string> Expanded, Dictionary<string, TrackFolder> Listings,
        TreeRow[] Rows, TreeRow? Selected, TreeRow[] Checked, SavedFolders? Saved, bool Local, bool Editing,
        double Scroll, double ScrollOffset, double EndPadding, string? Query, string Heading, string Message);

    private ImportState CaptureImportState() => new(_expanded, _listings, _rows.ToArray(), _selected,
        _checkedRows.ToArray(), _savedFolders, _local, _editing, _tree.ScrollY, _scrollOffset,
        _tree.EndPadding, CurrentImportQuery(), _heading.Text ?? "", _message.Text ?? "");

    private void RestoreImportState(ImportState previous)
    {
#if LAVPULSE_NEXT_SHARED_UI
        ResetSearchForest();
#endif
        ResetFolderSizes();
        _metadataCache.Clear();
        _expanded = previous.Expanded;
        _listings = previous.Listings;
        _rows.Clear();
        _rows.AddRange(previous.Rows);
        _checkedRows.Clear();
        _checkedRows.UnionWith(previous.Checked);
        _selected = previous.Selected;
        _savedFolders = previous.Saved;
        _local = previous.Local;
        _editing = previous.Editing;
        _scrollOffset = previous.ScrollOffset;
        _restoreFolderOffset = previous.Scroll;
        _tree.SetEndPadding(previous.EndPadding);
        _heading.Text = previous.Heading;
        _message.Text = previous.Message;
#if LAVPULSE_NEXT_SHARED_UI
        _listQuery.RestoreQueryText(previous.Query);
#endif
        PublishTree();
        if (_rows.FirstOrDefault() is { } row && _listings.TryGetValue(row.Folders[0].Id, out var listing))
            _ = ReadFolderSizesAsync(row.Folders[0], listing);
    }

    private void EndImportTransition()
    {
        _busy = false;
        if (!_closed && !_token.IsCancellationRequested) UpdateActions();
    }

    private sealed class EmptyImportActivation : IUiNavigationActivation
    {
        public ValueTask ApplyAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
        public ValueTask RollbackAsync() => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ImportActivation(TrackLibraryPanel panel, ImportState previous,
        RootCandidate candidate, SavedFolders? saved) : IUiNavigationActivation
    {
        private bool _attempted, _disposed;

        public ValueTask ApplyAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            panel._token.ThrowIfCancellationRequested();
            if (panel._closed || !ReferenceEquals(panel._listings, previous.Listings))
                throw new InvalidOperationException("The library changed before publication.");
            _attempted = true;
            panel.PublishRoot(candidate);
            panel._savedFolders = saved;
            if (!candidate.PreservePosition)
            {
                panel._restoreFolderOffset = 0;
                panel.RestoreFolderScroll();
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask RollbackAsync()
        {
            if (_attempted && !panel._closed) panel.RestoreImportState(previous);
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                panel.EndImportTransition();
            }
            return ValueTask.CompletedTask;
        }
    }
}
#endif
