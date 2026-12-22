using Laveyana.Audio.Catalog;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class LocalTrackStore
{
    private readonly SemaphoreSlim _catalogGate = new(1);
    private CatalogIndex? _catalogIndex;
    private string CatalogPath => Path.Combine(_root, "catalog-v1.json");

    private sealed class CatalogIndex
    {
        public TrackCatalogSnapshot Snapshot { get; }
        public Dictionary<Guid, CatalogArtist> Artists { get; }
        public Dictionary<string, CatalogRecording> Media { get; }
        public Dictionary<string, TrackDisplayMetadata> Display { get; }
        public Dictionary<string, ArtistCreditDraft[]> Credits { get; }
        public Dictionary<Guid, CatalogRecording> Recordings { get; }
        public ILookup<Guid, CatalogRecording> ChildrenByParent { get; }

        public CatalogIndex(TrackCatalogSnapshot snapshot, string mediaDirectory)
        {
            TrackCatalog.Validate(snapshot);
            Snapshot = snapshot;
            Artists = snapshot.Artists.ToDictionary(a => a.Id);
            Recordings = snapshot.Recordings.ToDictionary(record => record.Id);
            ChildrenByParent = snapshot.Recordings.Where(record => record.ParentId is not null)
                .ToLookup(record => record.ParentId!.Value);
            Media = snapshot.Recordings.Where(r => r.MediaKey is not null).ToDictionary(r => r.MediaKey!, StringComparer.Ordinal);
            Display = Media.ToDictionary(p => Path.Combine(mediaDirectory, p.Key), p => TrackCatalog.Draft(p.Value, Artists).Display,
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            Credits = Media.ToDictionary(p => Path.Combine(mediaDirectory, p.Key), p => TrackCatalog.Draft(p.Value, Artists).Artists, Display.Comparer);
        }
    }

    private string? CatalogKey(TrackFile file) => DisplayMetadataPath(file) is null ? null :
        Id(file) + TrackFile.StorageExtension(file.Name);

    private async Task<CatalogIndex> LoadCatalogLockedAsync(CancellationToken token)
    {
        if (_catalogIndex is { } cached) return cached;
        var snapshot = await ReadAsync(CatalogPath, TrackStoreJson.Default.TrackCatalogSnapshot, token).ConfigureAwait(false);
        if (snapshot is null && File.Exists(CatalogPath))
            throw new InvalidDataException("Каталог метаданных повреждён; исходный файл сохранён.");
        var index = new CatalogIndex(snapshot ?? TrackCatalogSnapshot.Empty, MediaDirectory);
        Volatile.Write(ref _catalogIndex, index);
        return index;
    }

    internal async Task<TrackCatalogSnapshot> ReadCatalogAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _catalogIndex) is { } index) return index.Snapshot;
        await _catalogGate.WaitAsync(token).ConfigureAwait(false);
        try { return (await LoadCatalogLockedAsync(token).ConfigureAwait(false)).Snapshot; }
        finally { _catalogGate.Release(); }
    }

    internal TrackDisplayMetadata? GetCatalogDisplay(TrackFile file) =>
        Volatile.Read(ref _catalogIndex) is { } index && file.LocalPath is { } path &&
        index.Display.TryGetValue(path, out var value) ? value : null;

    internal ArtistCreditDraft[]? GetCatalogCredits(TrackFile file) =>
        Volatile.Read(ref _catalogIndex) is { } index && file.LocalPath is { } path &&
        index.Credits.TryGetValue(path, out var credits) ? credits : null;

    internal async Task<ArtistProfile> ReadArtistProfileAsync(ArtistCreditDraft credit, CancellationToken token)
    {
        await ReadCatalogAsync(token).ConfigureAwait(false);
        var index = Volatile.Read(ref _catalogIndex)!;
        var artist = credit.ArtistId is { } id && index.Artists.TryGetValue(id, out var found) ? found : null;
        if (artist is null)
        {
            string normalized = TrackCatalogText.Normalize(credit.Name);
            var matches = index.Artists.Values.Where(a => TrackCatalogText.Normalize(a.Name) ==
                normalized).Take(2).ToArray();
            if (matches.Length == 1) artist = matches[0];
        }
        if (artist is null) return new(null, credit.Name, [], []);
        var files = CatalogFiles().Where(f => CatalogKey(f) is not null).ToDictionary(f => CatalogKey(f)!, StringComparer.Ordinal);
        return TrackCatalogProfiles.Build(index.Snapshot, artist, files);
    }

    internal async Task<TrackEditorRequest?> ReadCatalogEditorAsync(TrackFile file, TrackImportMetadataProposal proposal,
        CancellationToken token)
    {
        await ReadCatalogAsync(token).ConfigureAwait(false);
        var index = Volatile.Read(ref _catalogIndex)!;
        if (CatalogKey(file) is not { } key || !index.Media.TryGetValue(key, out var record)) return null;
        return new(proposal, TrackCatalog.Draft(record, index.Artists), record.Id);
    }

    internal async Task SaveCatalogBatchAsync(IReadOnlyList<(TrackFile File, TrackCatalogDraft Draft)> edits, CancellationToken token)
    {
        if (edits.Count == 0) return;
        await _catalogGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = await LoadCatalogLockedAsync(token).ConfigureAwait(false);
            var values = edits.Select(e => (Key: CatalogKey(e.File) is { } key && File.Exists(e.File.LocalPath)
                ? key : throw new InvalidDataException("Трек не принадлежит медиатеке."), e.Draft)).ToArray();
            var index = new CatalogIndex(TrackCatalog.Apply(current.Snapshot, values), MediaDirectory);
            await WriteAsync(CatalogPath, index.Snapshot, TrackStoreJson.Default.TrackCatalogSnapshot, token).ConfigureAwait(false);
            Volatile.Write(ref _catalogIndex, index);
        }
        finally { _catalogGate.Release(); }
    }

    private async Task RemoveCatalogRecordingAsync(TrackFile file, CancellationToken token)
    {
        if (CatalogKey(file) is not { } key) return;
        await _catalogGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = await LoadCatalogLockedAsync(token).ConfigureAwait(false);
            var snapshot = TrackCatalog.Remove(current.Snapshot, key);
            if (ReferenceEquals(snapshot, current.Snapshot)) return;
            var index = new CatalogIndex(snapshot, MediaDirectory);
            await WriteAsync(CatalogPath, snapshot, TrackStoreJson.Default.TrackCatalogSnapshot, token).ConfigureAwait(false);
            Volatile.Write(ref _catalogIndex, index);
        }
        finally { _catalogGate.Release(); }
    }

    internal TrackFile[] CatalogFiles() => LibrarySnapshot().Select(e => RestoreTrack(e.Track)).OfType<TrackFile>()
        .DistinctBy(file => CatalogKey(file)).ToArray();

    internal async Task<CatalogTreeNode[]> ReadCatalogTreeAsync(CancellationToken token)
    {
        var snapshot = await ReadCatalogAsync(token).ConfigureAwait(false);
        var files = CatalogFiles().Where(f => CatalogKey(f) is not null).ToDictionary(f => CatalogKey(f)!, StringComparer.Ordinal);
        var indexed = snapshot.Recordings.Where(r => r.MediaKey is not null).Select(r => r.MediaKey!).ToHashSet(StringComparer.Ordinal);
        var unindexed = files.Where(p => !indexed.Contains(p.Key)).Select(p => new CatalogTreeNode(
            new Guid(Convert.FromHexString(p.Key[..32])), Path.GetFileNameWithoutExtension(p.Value.Name), null, p.Value, []));
        return TrackCatalog.Tree(snapshot, files).Concat(unindexed).OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal async Task<(TrackCatalogDraft? Draft, CatalogTreeNode[] Related)> ReadRecordingDetailsAsync(
        TrackFile file, CancellationToken token)
    {
        await ReadCatalogAsync(token).ConfigureAwait(false);
        var index = Volatile.Read(ref _catalogIndex)!;
        if (CatalogKey(file) is not { } key || !index.Media.TryGetValue(key, out var current)) return (null, []);
        var draft = TrackCatalog.Draft(current, index.Artists);
        var root = current;
        while (root.ParentId is { } parent && index.Recordings.TryGetValue(parent, out var ancestor)) root = ancestor;
        var family = new List<CatalogRecording>();
        var pending = new Stack<CatalogRecording>();
        pending.Push(root);
        while (pending.TryPop(out var record))
        {
            token.ThrowIfCancellationRequested();
            if (record.Id != current.Id && record.MediaKey is not null) family.Add(record);
            foreach (var child in index.ChildrenByParent[record.Id]) pending.Push(child);
        }
        if (family.Count == 0) return (draft, []);
        var files = CatalogFiles().Where(f => CatalogKey(f) is not null).ToDictionary(f => CatalogKey(f)!, StringComparer.Ordinal);
        return (draft, family.Where(record => files.ContainsKey(record.MediaKey!)).Select(record =>
        {
            var display = TrackCatalog.Draft(record, index.Artists).Display;
            return new CatalogTreeNode(record.Id, display.Title, display.Artist, files[record.MediaKey!], []);
        }).OrderBy(record => record.Title, StringComparer.CurrentCultureIgnoreCase).ToArray());
    }

    internal async Task<TrackParentOption[]> ReadParentOptionsAsync(CancellationToken token)
    {
        await ReadCatalogAsync(token).ConfigureAwait(false);
        var index = Volatile.Read(ref _catalogIndex)!;
        return index.Snapshot.Recordings.Select(r =>
        {
            var display = TrackCatalog.Draft(r, index.Artists).Display;
            return new TrackParentOption(r.Id, (display.Artist is null ? "" : display.Artist + " — ") + display.Title +
                (r.MediaKey is null ? " (без аудио)" : ""), r.ParentId);
        }).OrderBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
