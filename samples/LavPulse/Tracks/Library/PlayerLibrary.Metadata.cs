using Laveyana.Audio.Catalog;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class PlayerLibrary
{
    public bool HasQueueMetadataRequest(TrackFile file)
    {
        lock (_cacheGate) return _queueMetadata.ContainsKey(file);
    }

    public Task<TrackMetadata> ReadQueueMetadataAsync(TrackFile file)
    {
        lock (_cacheGate)
        {
            ThrowIfClosing();
            _thumbnailAccess[file] = ++_access;
            if (!_queueMetadata.TryGetValue(file, out var task) || task.IsFaulted || task.IsCanceled)
                _queueMetadata[file] = task = BuildQueueMetadataAsync(ReadMetadataAsync(file));
            return task;
        }
    }

    private async Task<TrackMetadata> BuildQueueMetadataAsync(Task<TrackMetadata> metadata)
    {
        var info = await metadata.ConfigureAwait(false);
        return await CreateThumbnailAsync(info, lifetime, prioritized: true).ConfigureAwait(false);
    }

    private async Task<TrackMetadata> CreateThumbnailAsync(TrackMetadata info, CancellationToken token, bool prioritized = false)
    {
        if (info.Artwork.IsEmpty) return info;

        await _thumbnailSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var compute = await _analysisSlots.AcquireAuxiliaryAsync(token, prioritized).ConfigureAwait(false);
            var thumbnail = await ArtworkThumbnail.CreateAsync(info.Artwork, token).ConfigureAwait(false);
            return info with { Artwork = thumbnail };
        }
        finally
        {
            _thumbnailSlots.Release();
        }
    }

    /// <summary>Reads queue tags in parallel without making playback wait for the rest of a folder.</summary>
    public Task<TrackMetadata> ReadMetadataAsync(TrackFile file)
    {
        lock (_cacheGate)
        {
            ThrowIfClosing();
            _tagAccess[file] = ++_access;
            if (!_metadata.TryGetValue(file, out var task) || task.IsFaulted || task.IsCanceled)
            {
                // Queue rows need tags while the deck is still decoding the audio.
                if (_prepared.TryGetValue(file, out var pending) && pending.Work.IsCompletedSuccessfully)
                {
                    var track = pending.Work.Result;
                    task = Task.FromResult(new TrackMetadata(track.Title, track.Artist, track.Artwork) { Album = track.Album });
                }
                else task = ReadTagsAsync(file);
                _metadata[file] = task;
            }
            return task;
        }
    }

    public TrackDisplayMetadata? GetDisplayMetadata(TrackFile file) => store.GetDisplayMetadata(file);

    public TrackMetadata? GetMetadata(TrackFile file)
    {
        lock (_cacheGate)
        {
            if (!_queueMetadata.TryGetValue(file, out var task) || !task.IsCompletedSuccessfully) return null;
            _thumbnailAccess[file] = ++_access;
            return store.ApplyDisplayMetadata(file, task.Result);
        }
    }

    public Task<TrackMetadata> ReadLibraryMetadataAsync(TrackFile file, CancellationToken token) =>
        TrackLibraryWork(() => ReadLibraryThumbnailAsync(file, token));

    private async Task<TrackMetadata> ReadLibraryThumbnailAsync(TrackFile file, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        return store.ApplyDisplayMetadata(file, await CreateThumbnailAsync(await ReadTagsAsync(file, linked.Token).ConfigureAwait(false), linked.Token).ConfigureAwait(false));
    }

    private Task<TrackMetadata> ReadTagsAsync(TrackFile file) => ReadTagsAsync(file, lifetime, prioritized: true);

    private async Task<TrackMetadata> ReadTagsAsync(TrackFile file, CancellationToken token, bool prioritized = false)
    {
        var tags = await ReadRawTagsAsync(file, token, prioritized).ConfigureAwait(false);
        await ReadStoredDisplayMetadataAsync(file, token).ConfigureAwait(false);
        return store.ApplyDisplayMetadata(file, tags);
    }

    private async Task<TrackMetadata> ReadRawTagsAsync(TrackFile file, CancellationToken token, bool prioritized)
    {
        // Bound provider streams and temporary copies separately from CPU admission.
        await _metadataSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await preparation.ReadMetadataAsync(file, token,
                ct => _analysisSlots.AcquireAuxiliaryAsync(ct, prioritized)).ConfigureAwait(false);
        }
        finally { _metadataSlots.Release(); }
    }

    internal Task<TrackImportMetadataProposal?> InspectImportMetadataAsync(TrackFile file, CancellationToken token) =>
        TrackLibraryWork(() => InspectImportMetadataCoreAsync(file, token));

    private async Task<TrackImportMetadataProposal?> InspectImportMetadataCoreAsync(TrackFile file, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        token = linked.Token;
        await store.ReadCatalogAsync(token).ConfigureAwait(false);
        if (store.GetCatalogDisplay(file) is not null) return null;
        if (await store.ReadDisplayMetadataAsync(file, token).ConfigureAwait(false) is { } saved)
            return new(file.Name, saved.Title, saved.Artist, saved);
        var raw = await ReadRawTagsAsync(file, token, prioritized: false).ConfigureAwait(false);
        return TrackImportMetadata.Analyze(file.Name, raw) ?? new(file.Name,
            raw.Title, raw.Artist, new(raw.Title, raw.Artist));
    }

    internal async Task SetImportedMetadataAsync(TrackFile file, TrackDisplayMetadata value, CancellationToken token)
    {
        await store.SaveDisplayMetadataAsync(file, value, token).ConfigureAwait(false);
        lock (_cacheGate)
        {
            bool Same(TrackFile other) => string.Equals(other.LocalPath, file.LocalPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            // Keep in-flight tag and thumbnail work tracked for shutdown. Reads project
            // the latest local override without discarding the original artwork task.
            foreach (var entry in _decodedFiles)
                if (Same(entry.Value)) entry.Key.SetDisplayMetadata(value);
        }
    }

    internal Task<TrackEditorRequest> CreateTrackEditorAsync(TrackFile file, CancellationToken token) =>
        TrackLibraryWork(() => CreateTrackEditorCoreAsync(file, token));

    private async Task<TrackEditorRequest> CreateTrackEditorCoreAsync(TrackFile file, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        token = linked.Token;
        var tags = await ReadRawTagsAsync(file, token, prioritized: true).ConfigureAwait(false);
        var parsed = TrackImportMetadata.Parse(file.Name) ?? new TrackDisplayMetadata(tags.Title, tags.Artist);
        var proposal = new TrackImportMetadataProposal(file.Name, tags.TitleFromFileName ? null : tags.Title, tags.Artist, parsed);
        var saved = await store.ReadDisplayMetadataAsync(file, token).ConfigureAwait(false);
        var request = await store.ReadCatalogEditorAsync(file, proposal, token).ConfigureAwait(false) ??
            new(proposal, TrackCatalogText.Parse(saved ?? proposal.Suggested));
        return request with { File = file };
    }

    internal Task SaveCatalogEditsAsync(IReadOnlyList<(TrackFile File, TrackCatalogDraft Draft)> edits, CancellationToken token) =>
        RunCatalogWorkAsync(async ct =>
        {
            await store.SaveCatalogBatchAsync(edits, ct).ConfigureAwait(false);
            lock (_cacheGate)
            {
                foreach (var entry in _decodedFiles)
                    if (store.GetCatalogDisplay(entry.Value) is { } value) entry.Key.SetDisplayMetadata(value);
            }
            return true;
        }, token);

    private async Task ReadStoredDisplayMetadataAsync(TrackFile file, CancellationToken token)
    {
        try { await store.ReadDisplayMetadataAsync(file, token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void PublishDecodedMetadata(CachedTrack track, TrackFile file)
    {
        lock (_cacheGate)
        {
            if (store.GetDisplayMetadata(file) is { } value) track.SetDisplayMetadata(value);
            _decodedFiles[track] = file;
        }
    }
}
