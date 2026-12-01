using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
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
