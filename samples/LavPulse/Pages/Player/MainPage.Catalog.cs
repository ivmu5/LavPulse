using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private async Task<TrackEditorDetails> ReadTrackDetailsAsync(TrackFile file, CancellationToken token)
    {
        string reportPath = Path.Combine(FileSystem.AppDataDirectory, "track-reports-v1.json");
        var report = await Task.Run(async () =>
        {
            var storage = await _trackStore.ReadStorageReportAsync(file, token).ConfigureAwait(false);
            long shared = 0;
            try { shared = new FileInfo(reportPath).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return storage with { SharedReportsBytes = shared };
        }, token);
        ReadOnlyMemory<byte> artwork = default;
        try { artwork = (await _library.ReadMetadataAsync(file).WaitAsync(token)).Artwork; }
        catch (Exception ex) when (ex is not OperationCanceledException) { System.Diagnostics.Debug.WriteLine(ex); }
        return new(artwork, report, report.LastAnalysis);
    }

    private Task OpenArtistAsync(ArtistCreditDraft credit) => RunListActionAsync(async () =>
    {
        if (_closed) return;
        var token = _lifetime.Token;
        var profile = await Task.Run(() => _trackStore.ReadArtistProfileAsync(credit, token), token);
        if (_closed) return;
        // An import/editor may own the import gate. Its nested profile is read-only.
        bool readOnly = _view.HasTrackEditor;
        await _view.ShowArtistProfileAsync(profile, readOnly ? null : EditCatalogTrackAsync,
            readOnly ? null : AddCatalogTrackAsync, readOnly ? null : PlayCatalogTrackAsync, token,
            readOnly ? null : ShowCatalogTrackActionsAsync);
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

    private async Task ShowTrackInfoAsync(TrackFile file)
    {
        var report = await ReadTrackDetailsAsync(file, _lifetime.Token);
        if (!_closed) await _view.ShowStorageReportAsync(report.Storage, _lifetime.Token);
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
        ? ShowQueueActionsAsync([QueueFile(file) ?? file], null) : Task.CompletedTask;

    private async Task<CatalogTreeNode[]> OpenCompositionTreeAsync(CancellationToken token)
    {
        await (_restoreQueue ??= RestoreLocalQueueAsync());
        await _importGate.WaitAsync(token);
        try
        {
            // Lazy migration of older local tracks; retain original tags and PCM. One catalog write per batch.
            var files = await Task.Run(_trackStore.CatalogFiles, token);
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
            return await Task.Run(() => _trackStore.ReadCatalogTreeAsync(token), token);
        }
        finally { _importGate.Release(); }
    }

    private async Task EditCatalogTrackAsync(TrackFile file)
    {
        if (_closed) return;
        var token = _lifetime.Token;
        await _importGate.WaitAsync(token);
        try
        {
            var request = await _library.CreateTrackEditorAsync(file, token);
            var parents = await _trackStore.ReadParentOptionsAsync(token);
            var artists = (await _trackStore.ReadCatalogAsync(token)).Artists;
            var choices = await _view.ReviewTrackCatalogAsync([request], parents, artists, token);
            if (choices is null || _closed) return;
            await _library.SaveCatalogEditsAsync([(file, choices[0])], token);
            RefreshCatalogPresentation(file);
        }
        finally { _importGate.Release(); }
    }

    private void RefreshCatalogPresentation(TrackFile file)
    {
        if (_closed) return;
        _view.RefreshImportedMetadata();
        if (file.LocalPath is { } path && _view.Panel is TrackLibraryPanel panel)
            panel.RefreshImportedMetadata([path]);
        UpdateQueue();
        UpdateSystemPlayback(_playback.PresentedSnapshot.Current, force: true);
    }

    private async Task AddCatalogTrackAsync(TrackFile file)
    {
        await ImportLocalTracksAsync([new Tracks.FolderTrack(file, [])], loadFirst: true, alreadyLocal: true);
        if (!_closed && !IsLoadingFirst) await SelectDefaultAsync();
    }

    private async Task PlayCatalogTrackAsync(TrackFile file)
    {
        await ImportLocalTracksAsync([new Tracks.FolderTrack(file, [])], loadFirst: false, alreadyLocal: true);
        if (!_closed && QueueFile(file) is { } queued)
        {
            _view.ShowQueueFeed();
            await ChooseAsync(queued, autoPlay: true);
        }
    }
}
