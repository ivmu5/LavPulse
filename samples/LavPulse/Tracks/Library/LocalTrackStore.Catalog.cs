using Laveyana.Audio.Catalog;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class LocalTrackStore
{
    internal Task<TrackCatalogSnapshot> ReadCatalogAsync(CancellationToken token) => _catalogStore.ReadSnapshotAsync(token);

    internal TrackDisplayMetadata? GetCatalogDisplay(TrackFile file) => _catalogStore.GetCatalogDisplay(file.LocalPath);

    internal ArtistCreditDraft[]? GetCatalogCredits(TrackFile file) => _catalogStore.GetCatalogCredits(file.LocalPath);

    internal Task<ArtistProfile> ReadArtistProfileAsync(ArtistCreditDraft credit, CancellationToken token) =>
        _catalogStore.ReadArtistProfileAsync(credit, token);

    internal async Task<TrackEditorRequest?> ReadCatalogEditorAsync(TrackFile file, TrackImportMetadataProposal proposal,
        CancellationToken token) =>
        await _catalogStore.ReadRecordingAsync(file, token).ConfigureAwait(false) is { } recording
            ? new(proposal, recording.Draft, recording.RecordingId) : null;

    internal Task SaveCatalogBatchAsync(IReadOnlyList<(TrackFile File, TrackCatalogDraft Draft)> edits, CancellationToken token) =>
        _catalogStore.SaveBatchAsync(edits, token);

    internal TrackFile[] CatalogFiles() => _catalogStore.ListFiles();

    internal Task<CatalogTreeNode[]> ReadCatalogTreeAsync(CancellationToken token) => _catalogStore.ReadTreeAsync(token);

    internal Task<(TrackCatalogDraft? Draft, CatalogTreeNode[] Related)> ReadRecordingDetailsAsync(
        TrackFile file, CancellationToken token) => _catalogStore.ReadRecordingDetailsAsync(file, token);

    internal async Task<TrackParentOption[]> ReadParentOptionsAsync(CancellationToken token)
    {
        var snapshot = await _catalogStore.ReadSnapshotAsync(token).ConfigureAwait(false);
        var artists = snapshot.Artists.ToDictionary(artist => artist.Id);
        return snapshot.Recordings.Select(record =>
        {
            var display = TrackCatalog.Draft(record, artists).Display;
            return new TrackParentOption(record.Id, (display.Artist is null ? "" : display.Artist + " — ") + display.Title +
                (record.MediaKey is null ? " (без аудио)" : ""), record.ParentId);
        }).OrderBy(option => option.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
