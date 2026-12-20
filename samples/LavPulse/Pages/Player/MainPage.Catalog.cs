using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private long _informationRequest;
    private async Task<TrackEditorDetails> ReadTrackDetailsAsync(TrackFile file, CancellationToken token)
    {
        var storage = ReadTrackStorageReportAsync(file, token);
        ReadOnlyMemory<byte> artwork = default;
        try { artwork = (await _library.ReadMetadataAsync(file).WaitAsync(token)).Artwork; }
        catch (Exception ex) when (ex is not OperationCanceledException) { System.Diagnostics.Debug.WriteLine(ex); }
        var report = await storage;
        return new(artwork, report, report.LastAnalysis);
    }

    private Task<TrackStorageReport> ReadTrackStorageReportAsync(TrackFile file, CancellationToken token)
    {
        string reportPath = Path.Combine(FileSystem.AppDataDirectory, "track-reports-v1.json");
        return Task.Run(async () =>
        {
            var storage = await _trackStore.ReadStorageReportAsync(file, token).ConfigureAwait(false);
            long shared = 0;
            try { shared = new FileInfo(reportPath).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return storage with { SharedReportsBytes = shared };
        }, token);
    }

    private Task OpenArtistAsync(ArtistCreditDraft credit) => RunListActionAsync(async () =>
    {
        if (_closed) return;
        long start = StartPageMeasurement();
        long request = ++_informationRequest;
        var origin = _view.Panel;
        var token = _lifetime.Token;
        bool readOnly = _view.HasTrackEditor;
        var profile = await _library.RunCatalogWorkAsync(ct => _trackStore.ReadArtistProfileAsync(credit, ct), token, prioritized: true);
        if (!IsCurrentInformationRequest(request, origin, readOnly)) return;
        if (await _view.ShowArtistProfilePageAsync(profile, readOnly ? null : EditCatalogTrackAsync,
            readOnly ? null : AddCatalogTrackAsync, readOnly ? null : PlayCatalogTrackAsync, token, CloseInformationPage,
            readOnly ? null : ShowCatalogTrackActionsAsync, InformationPageOpened))
            RecordPageMeasurement(start, "Artist");
    });

    private async Task ShowTrackArtistsAsync(TrackFile file)
    {
        await _trackStore.ReadCatalogAsync(_lifetime.Token);
        var credits = _trackStore.GetCatalogCredits(file) ??
            TrackCatalogText.SplitCredits((await _library.ReadMetadataAsync(file)).Artist);
        if (credits.Length == 0) { await _view.NotifyActionAsync("Исполнители", "Исполнитель не указан."); return; }
        if (credits.Length == 1) { await OpenArtistAsync(credits[0]); return; }
        var options = credits.Select((credit, i) => new ActionMenuOption(i.ToString(), credit.Name)).ToArray();
        var chosen = await _view.ChooseActionAsync("Исполнители", options);
        if (int.TryParse(chosen, out int index) && index >= 0 && index < credits.Length)
            await OpenArtistAsync(credits[index]);
    }

    private async Task ShowTrackInfoAsync(TrackFile file, CancellationToken? loadToken = null,
        Action<View, Func<Task>?>? prepare = null)
    {
        if (_closed) return;
        long start = StartPageMeasurement();
        long request = ++_informationRequest;
        var origin = _view.Panel;
        bool readOnly = _view.HasTrackEditor;
        var token = _lifetime.Token;
        var loading = loadToken ?? token;
        var catalogTask = Task.Run(() => _trackStore.ReadRecordingDetailsAsync(file, loading), loading);
        var storageTask = ReadTrackStorageReportAsync(file, loading);
        var tagsTask = _library.ReadMetadataAsync(file).WaitAsync(loading);
        var ratingsTask = file.LocalPath is { } path
            ? Task.Run(() => _reports.ReadTrackAsync(Path.GetFileNameWithoutExtension(path), loading), loading)
            : Task.FromResult<Tracks.TrackIssueReport?>(null);
        await Task.WhenAll(catalogTask, storageTask, tagsTask, ratingsTask);
        loading.ThrowIfCancellationRequested();
        if (!IsCurrentInformationRequest(request, origin, readOnly)) return;
        var (draft, related) = await catalogTask;
        var ratings = (await ratingsTask)?.Feedback ?? [];
        int positive = ratings.Count(rating => rating.Positive);
        var metadata = await tagsTask;
        var storage = await storageTask;
        Action<TrackCatalogDraft?, Func<Task>?>? update = null;
        update = await _view.ShowRecordingPageAsync(file, metadata, draft, new(metadata.Artwork, storage, storage.LastAnalysis), positive,
            ratings.Length - positive, CloseInformationPage, readOnly ? null : () => RunListActionAsync(EditAndRefreshAsync),
            OpenRelated(related), token, InformationPageOpened,
            play: readOnly ? null : () => RunListActionAsync(() => PlayCatalogTrackAsync(file)),
            addToQueue: readOnly ? null : () => RunListActionAsync(() => AddCatalogTrackAsync(file)), prepare: prepare);
        if (update is not null && prepare is null) RecordPageMeasurement(start, "Recording");

        Func<Task>? OpenRelated(CatalogTreeNode[] recordings) => recordings.Length == 0 ? null : () =>
            _view.ShowRelatedRecordingsPageAsync(recordings,
                item => RunListActionAsync(() => ShowTrackInfoAsync(item)), CloseInformationPage, token, file.LocalPath);

        async Task EditAndRefreshAsync()
        {
            if (!await SaveTrackCatalogEditAsync(file)) return;
            var (edited, family) = await Task.Run(() => _trackStore.ReadRecordingDetailsAsync(file, token), token);
            update?.Invoke(edited, OpenRelated(family));
        }
    }

    private bool IsCurrentInformationRequest(long request, View? origin, bool wasEditing) =>
        !_closed && request == _informationRequest && ReferenceEquals(origin, _view.Panel) &&
        wasEditing == _view.HasTrackEditor;

    private void InformationPageOpened()
    {
        _view.SuspendPlayerAnimations();
        UpdatePositionRefreshInterval();
        UpdateSpectrumAnalysis();
#if !LAVPULSE_OWNED_WORKSPACE
        RecordOpeningScreen();
#endif
    }

    private void CloseInformationPage()
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (_view.IsInformationPageOpen)
            TryNavigateBack(Laveyana.Maui.UI.Input.UiInputSource.Control);
#else
        ++_informationRequest;
        if (!_view.TryCloseInformationPage()) return;
        RefreshAfterInformationPageClosed();
#endif
    }

    private void RefreshAfterInformationPageClosed()
    {
        if (_closed) return;
        UpdatePositionRefreshInterval();
        UpdateSpectrumAnalysis();
        if (IsPlayerVisible)
        {
            RestorePlayer(_playback.PresentedSnapshot);
            if (_worker is not null) _view.StartPlaybackVisuals(() => _playback.Spectrum);
        }
    }

    private ArtistCreditDraft[]? CurrentArtistCredits(CachedTrack track) =>
        _library.Find(track) is { } file ? _trackStore.GetCatalogCredits(file) : null;

    private async Task<(long? Audio, long? Data)> CurrentStorageSummaryAsync(CachedTrack track)
    {
        if (_library.Find(track) is not { } file) return (null, null);
        var token = _lifetime.Token;
        // FileInfo.Length and opening the analysis manifest are synchronous even when the JSON read is async.
        var (audio, total) = await Task.Run(async () => await _trackStore.ReadTrackStorageSummaryAsync(file, token)
            .ConfigureAwait(false), token);
        return (audio, audio is long bytes && total is long used ? Math.Max(0, used - bytes) : null);
    }

    private Task CurrentTrackInfoAsync(CachedTrack track) => _library.Find(track) is { } file
        ? RunListActionAsync(() => ShowTrackInfoAsync(file)) : Task.CompletedTask;

    private async Task ShowCatalogTrackActionsAsync(TrackFile file)
    {
        var options = new[] { EditTrack, TrackArtists, TrackInfo, PlayNow, AddQueue };
        var choice = await _view.ChooseActionAsync(file.Name, ContextOptions(options));
        if (_closed) return;
        await RunListActionAsync(async () =>
        {
            switch (choice)
            {
                case EditTrack: await EditCatalogTrackAsync(file); break;
                case TrackArtists: await ShowTrackArtistsAsync(file); break;
                case TrackInfo: await ShowTrackInfoAsync(file); break;
                case PlayNow: await PlayCatalogTrackAsync(file); break;
                case AddQueue: await AddCatalogTrackAsync(file); break;
            }
        });
    }

    private Task CurrentTrackMenuAsync(CachedTrack track) => _library.Find(track) is { } file
        ? ShowQueueActionsAsync(new[] { QueueFile(file) ?? file }, null) : Task.CompletedTask;

    private async Task<CatalogTreeNode[]> OpenCompositionTreeAsync(CancellationToken token)
    {
        await (_restoreQueue ??= RestoreLocalQueueAsync());
        await _importGate.WaitAsync(token);
        try
        {
            // Lazy migration of older local tracks; retain original tags and PCM. One catalog write per batch.
            var files = await _library.RunCatalogWorkAsync(ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult(_trackStore.CatalogFiles()); }, token);
            var missing = new List<(TrackFile File, TrackCatalogDraft Draft)>();
            int errors = 0;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (await _library.InspectImportMetadataAsync(file, token) is { } proposal)
                    {
                        var display = proposal.HasConflict
                            ? new TrackDisplayMetadata(proposal.TaggedTitle ?? proposal.Parsed.Title, proposal.TaggedArtist ?? proposal.Parsed.Artist)
                            : proposal.Suggested;
                        var draft = TrackCatalogText.Parse(display);
                        // Do not guess links or split ambiguous artist names during legacy migration.
                        if (proposal.HasConflict || TrackCatalogText.AmbiguousCredits(display.Artist))
                            draft = draft with { AutoGroup = false };
                        missing.Add((file, draft));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { errors++; System.Diagnostics.Debug.WriteLine(ex); }
            }
            if (missing.Count > 0) await _library.SaveCatalogEditsAsync(missing, token);
            if (errors > 0 && !_closed) _view.Status.Text = $"Не удалось прочитать метаданные: {errors}.";
            return await _library.RunCatalogWorkAsync(_trackStore.ReadCatalogTreeAsync, token, prioritized: true);
        }
        finally { _importGate.Release(); }
    }

    private Task EditCatalogTrackAsync(TrackFile file) => SaveTrackCatalogEditAsync(file);

    private async Task<bool> SaveTrackCatalogEditAsync(TrackFile file)
    {
        if (_closed || _view.HasTrackEditor) return false;
        long navigation = ++_informationRequest;
        var origin = _view.Panel;
        var token = _lifetime.Token;
        await _importGate.WaitAsync(token);
        try
        {
            var request = await _library.CreateTrackEditorAsync(file, token);
            var parents = await _trackStore.ReadParentOptionsAsync(token);
            var artists = (await _trackStore.ReadCatalogAsync(token)).Artists;
            if (!IsCurrentInformationRequest(navigation, origin, wasEditing: false)) return false;
            var choices = await _view.ReviewTrackCatalogAsync(new[] { request }, parents, artists, token,
                InformationPageOpened, RefreshAfterInformationPageClosed);
            if (choices is null || _closed) return false;
            await _library.SaveCatalogEditsAsync(new[] { (file, choices[0]) }, token);
            RefreshCatalogPresentation(file);
            return true;
        }
        finally { _importGate.Release(); }
    }

    private void RefreshCatalogPresentation(TrackFile file)
    {
        if (_closed) return;
        _view.RefreshImportedMetadata();
        if (file.LocalPath is { } path && _view.Panel is TrackLibraryPanel panel)
            panel.RefreshImportedMetadata(new[] { path });
        UpdateQueue();
        UpdateSystemPlayback(_playback.PresentedSnapshot.Current, force: true);
    }

    private async Task AddCatalogTrackAsync(TrackFile file)
    {
        await ImportLocalTracksAsync(new[] { new Tracks.FolderTrack(file, []) }, loadFirst: true, alreadyLocal: true);
        if (!_closed && !IsLoadingFirst) await SelectDefaultAsync();
    }

    private async Task PlayCatalogTrackAsync(TrackFile file)
    {
        await ImportLocalTracksAsync(new[] { new Tracks.FolderTrack(file, []) }, loadFirst: false, alreadyLocal: true);
        if (!_closed && QueueFile(file) is { } queued)
        {
            _view.ShowQueueFeed();
            await ChooseAsync(queued, autoPlay: true);
        }
    }
}
