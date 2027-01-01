using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Tracks;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private bool OpenTrackLibrary()
    {
        if (_pickerOpen) return false;
#if LAVPULSE_OWNED_WORKSPACE
        return RequestPrimaryPanel(PrimaryPage.Library);
#else
        var library = OpenPanel(CreateTrackLibraryPanel);
        if (library is null) return false;
        _ = library.InitializeAsync();
        return true;
#endif
    }

    private TrackLibraryPanel CreateTrackLibraryPanel()
    {
        var library = new TrackLibraryPanel(
            () => Window is { } window ? WithPickerAsync(() => PlatformTrackFolder.PickAsync(window, _lifetime.Token))
                : Task.FromResult<TrackFolderSource?>(null),
            OpenSavedLibraryAsync, ImportLibrarySelectionAsync, _library.ReadLibraryMetadataAsync,
            ListLibraryScanTracksAsync, ScanLibraryTrackAsync, _library.HasAnalysis, _settings.ComputeBudget,
            RemoveLibrarySelectionAsync, ClosePanel, _lifetime.Token,
            _trackStore.ReadTrackStorageSizeAsync, _settings.ScanReturnSeconds,
            _library.AnalysisParallelismSnapshot);
        try
        {
#if LAVPULSE_NEXT_SHARED_UI
            library.ConfigureSearchMetadata(_library.GetDisplayMetadata);
#endif
            library.ConfigureMixRhythm(_library.ReadMixRhythm);
            library.BackgroundScanRequested = StartLibraryNotificationScan;
            library.ConfigureListActions(_settings,ShowLibraryActionsAsync,ExecuteLibrarySwipeAsync);
            library.SelectionActionRequested = ExecuteLibrarySelectionActionAsync;
            library.ConfigureCatalog(OpenCompositionTreeAsync, EditCatalogTrackAsync, AddCatalogTrackAsync, PlayCatalogTrackAsync,
                ShowCatalogTrackActionsAsync, OpenArtistAsync);
#if LAVPULSE_OWNED_WORKSPACE
            library.ManagedImportRequested = root => RequestImportAsync(library, root);
            library.ManagedImportBackRequested = () => TryNavigateBack(Laveyana.Maui.UI.Input.UiInputSource.Control);
#else
            library.ImportFolderOpened += () =>
            {
                if (!_closed && ReferenceEquals(_view.Panel, library)) RecordOpeningScreen();
            };
            library.ImportFolderClosed += root =>
            {
                if (!_closed && ReferenceEquals(_view.Panel, library))
                    _forwardNavigation.Push(PlayerRoute.Import(root));
            };
#endif
            return library;
        }
        catch
        {
            ReleasePrimaryPanel(library);
            throw;
        }
    }

    private int _mixRhythmRefreshPending;

    private void OnMixRhythmChanged()
    {
        if (Interlocked.Exchange(ref _mixRhythmRefreshPending, 1) != 0) return;
        try
        {
            if (Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(100), () =>
            {
                Interlocked.Exchange(ref _mixRhythmRefreshPending, 0);
                if (!_closed && _windowVisible) _view.RefreshMixRhythm();
                if (!_closed && _recommendations && _shownCurrent is { } playing &&
                    !ReferenceEquals(_recommendationRhythm, playing.EffectiveRhythm))
                    _ = EnsureRecommendationsAsync();
            })) return;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        Interlocked.Exchange(ref _mixRhythmRefreshPending, 0);
    }

    private void OnTrackStorageChanged(string path) => Dispatcher.Dispatch(() =>
    {
        if (_closed) return;
        if (_view.Panel is TrackLibraryPanel library) library.RefreshTrackStorageSize(path);
        if (new[] { _shownCurrent, _shownIncoming }.Any(track => track is not null &&
            _library.Find(track)?.LocalPath is { } media && string.Equals(media, path,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            _view.RefreshTrackCardStorage();
    });

    private async Task<TrackFolderSource> OpenSavedLibraryAsync()
    {
        await (_restoreQueue ??= RestoreLocalQueueAsync());
        return await _library.RunCatalogWorkAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(_trackStore.OpenLibrary(_trackStore.LibrarySnapshot()));
        }, _lifetime.Token, prioritized: true);
    }

    private async Task<int> ImportLibrarySelectionAsync(TrackLibrarySelection selection, bool addToQueue)
    {
        var folders = selection.Folders;
        var files = selection.File is { } file
            ? (FolderTrack[])[new(file, folders.Select(folder => new StoredFolder(folder.Id, folder.Name)).ToArray())]
            : await TrackFolderReader.ReadTracksAsync(folders[^1], _lifetime.Token,
                folders.Take(folders.Count - 1).ToArray());
        var (_, updated) = await ImportLocalTracksAsync(files, loadFirst: addToQueue, alreadyLocal: selection.Local,
            addToQueue: addToQueue);
        if (addToQueue && !_closed && !IsLoadingFirst) _ = SelectDefaultAsync();
        return updated;
    }

    private static async Task<IReadOnlyList<TrackFile>> ListLibraryScanTracksAsync(TrackLibrarySelection selection,
        CancellationToken token) => selection.File is { } file ? [file] :
        (await TrackFolderReader.ReadTracksAsync(selection.Folders[^1], token))
        .Select(item => item.File).DistinctBy(track => track.LocalPath).ToArray();

    private Task<bool> ScanLibraryTrackAsync(TrackFile file, bool replaceAnalysis, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return _library.ScanLibraryTrackAsync(_library.Add(new[] { file }, [])[0], replaceAnalysis, token);
    }

    private async Task<int> RemoveLibrarySelectionAsync(TrackLibrarySelection selection)
    {
        if (_closed || !selection.Local) return 0;
        await _importGate.WaitAsync(_lifetime.Token);
        try
        {
            int removed = _trackStore.ForgetLibraryItem(selection.Folders[^1].Id, selection.File);
            if (removed > 0) await SaveQueueAsync();
            return removed;
        }
        finally { _importGate.Release(); }
    }

    /// <summary>Serializes native picker launches and reports a picker error in the player.</summary>
    private async Task<T?> WithPickerAsync<T>(Func<Task<T?>> pick) where T : class
    {
        if (_closed || _pickerOpen)
        {
            return null;
        }

        _pickerOpen = true;
        try
        {
            return await pick();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("files.picker", ex);
            if (!_closed) _view.Status.Text = $"Не удалось открыть файлы. {ex.Message}";
            return null;
        }
        finally
        {
            _pickerOpen = false;
        }
    }
}


