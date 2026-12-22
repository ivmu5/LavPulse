using System.Text.Json.Serialization;
using Laveyana.Audio.Catalog;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>Persists the structured catalog and display overrides for one active library.</summary>
public sealed partial class TrackCatalogStore(QueueLibraryStore library)
{
    private readonly QueueLibraryStore _library = library;
    private readonly string _catalogPath = Path.Combine(library.Root, "catalog-v1.json");
    private readonly SemaphoreSlim _gate = new(1);
    private CatalogIndex? _index;

    private sealed class CatalogIndex
    {
        public TrackCatalogSnapshot Snapshot { get; }
        public Dictionary<Guid, CatalogArtist> Artists { get; }
        public Dictionary<Guid, CatalogRecording> Recordings { get; }
        public ILookup<Guid, CatalogRecording> Children { get; }
        public Dictionary<string, CatalogRecording> Media { get; }
        public ILookup<string, CatalogArtist> ArtistNames { get; }
        public Dictionary<string, (TrackDisplayMetadata Display, ArtistCreditDraft[] Credits)> Presentation { get; } = new(PathComparer);

        public CatalogIndex(TrackCatalogSnapshot snapshot, ContentAddressedMediaStore media)
        {
            Snapshot = snapshot;
            Artists = snapshot.Artists.ToDictionary(artist => artist.Id);
            Recordings = snapshot.Recordings.ToDictionary(record => record.Id);
            Children = snapshot.Recordings.Where(record => record.ParentId is not null).ToLookup(record => record.ParentId!.Value);
            Media = snapshot.Recordings.Where(record => record.MediaKey is not null)
                .ToDictionary(record => record.MediaKey!, StringComparer.Ordinal);
            ArtistNames = snapshot.Artists.ToLookup(artist => TrackCatalogText.Normalize(artist.Name), StringComparer.Ordinal);
            foreach (var (key, record) in Media)
            {
                var draft = TrackCatalog.Draft(record, Artists);
                Presentation.Add(media.MediaPath(key), (draft.Display, draft.Artists));
            }
        }
    }

    private async Task<CatalogIndex> LoadLockedAsync(CancellationToken token)
    {
        if (_index is { } cached) return cached;
        var snapshot = await AtomicJsonFile.ReadAsync(_catalogPath, CatalogStoreJson.Default.TrackCatalogSnapshot, token)
            .ConfigureAwait(false);
        if (snapshot is null && File.Exists(_catalogPath))
            throw new InvalidDataException("Каталог метаданных повреждён; исходный файл сохранён.");
        snapshot ??= TrackCatalogSnapshot.Empty;
        TrackCatalog.Validate(snapshot);
        var index = new CatalogIndex(snapshot, _library.Media);
        Volatile.Write(ref _index, index);
        return index;
    }

    private async Task<CatalogIndex> ReadIndexAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _index) is { } cached) return cached;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { return await LoadLockedAsync(token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<TrackCatalogSnapshot> ReadSnapshotAsync(CancellationToken token)
    {
        var index = await ReadIndexAsync(token).ConfigureAwait(false);
        var snapshot = index.Snapshot;
        // The existing catalog DTOs expose arrays. Never return arrays owned by an index.
        return new((CatalogArtist[])snapshot.Artists.Clone(), snapshot.Recordings.Select(record => record with
        {
            Artists = (CatalogCredit[])record.Artists.Clone(),
            Versions = record.Versions.Select(version => version with
            {
                Artists = (CatalogCredit[])version.Artists.Clone()
            }).ToArray()
        }).ToArray());
    }

    public TrackDisplayMetadata? GetCatalogDisplay(string? mediaPath) =>
        Volatile.Read(ref _index) is { } index && mediaPath is not null &&
        index.Presentation.TryGetValue(mediaPath, out var value) ? value.Display : null;

    public ArtistCreditDraft[]? GetCatalogCredits(string? mediaPath) =>
        Volatile.Read(ref _index) is { } index && mediaPath is not null &&
        index.Presentation.TryGetValue(mediaPath, out var value) ? (ArtistCreditDraft[])value.Credits.Clone() : null;

    public async Task SaveBatchAsync(IReadOnlyList<(TrackFile File, TrackCatalogDraft Draft)> edits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (edits.Count == 0) return;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = await LoadLockedAsync(token).ConfigureAwait(false);
            var values = edits.Select(edit => (RequireMediaKey(edit.File, mustExist: true), edit.Draft)).ToArray();
            await SaveLockedAsync(TrackCatalog.Apply(current.Snapshot, values), token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Deletes an owned original, its legacy override and its library memberships.
    /// The caller coordinates playback/analysis and persists the next queue snapshot.</summary>
    public async Task DeleteTrackAsync(TrackFile file, CancellationToken token)
    {
        string key = RequireMediaKey(file, mustExist: false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = await LoadLockedAsync(token).ConfigureAwait(false);
            var snapshot = TrackCatalog.Remove(current.Snapshot, key);
            token.ThrowIfCancellationRequested();
            string path = _library.Media.MediaPath(key);
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { }
            _library.ForgetMedia(file);
            _overrides.TryRemove(path, out _);
            StorageFiles.TryDelete(OverridePath(key));
            // Finish catalog cleanup even if the caller cancels after deleting the original.
            if (!ReferenceEquals(snapshot, current.Snapshot))
                await SaveLockedAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task SaveLockedAsync(TrackCatalogSnapshot snapshot, CancellationToken token)
    {
        var index = new CatalogIndex(snapshot, _library.Media);
        await AtomicJsonFile.WriteAsync(_catalogPath, snapshot, CatalogStoreJson.Default.TrackCatalogSnapshot, token)
            .ConfigureAwait(false);
        Volatile.Write(ref _index, index);
    }

    private string RequireMediaKey(TrackFile file, bool mustExist) =>
        _library.Media.GetOwnedMediaKey(file) is { } key && (!mustExist || File.Exists(_library.Media.MediaPath(key)))
            ? key : throw new InvalidDataException("Трек не принадлежит локальной медиатеке.");

    public TrackFile[] ListFiles() => _library.ReadMediaFiles(default).Values.ToArray();

    public async Task<(TrackCatalogDraft Draft, Guid RecordingId)?> ReadRecordingAsync(TrackFile file, CancellationToken token)
    {
        var index = await ReadIndexAsync(token).ConfigureAwait(false);
        return _library.Media.GetOwnedMediaKey(file) is { } key && index.Media.TryGetValue(key, out var record)
            ? (TrackCatalog.Draft(record, index.Artists), record.Id) : null;
    }

    public async Task<ArtistProfile> ReadArtistProfileAsync(ArtistCreditDraft credit, CancellationToken token)
    {
        var index = await ReadIndexAsync(token).ConfigureAwait(false);
        var artist = credit.ArtistId is { } id && index.Artists.TryGetValue(id, out var found) ? found : null;
        if (artist is null)
        {
            var matches = index.ArtistNames[TrackCatalogText.Normalize(credit.Name)].Take(2).ToArray();
            if (matches.Length == 1) artist = matches[0];
        }
        return artist is null ? new(null, credit.Name, [], []) :
            TrackCatalogProfiles.Build(index.Snapshot, artist, _library.ReadMediaFiles(token));
    }

    public async Task<CatalogTreeNode[]> ReadTreeAsync(CancellationToken token)
    {
        var index = await ReadIndexAsync(token).ConfigureAwait(false);
        var files = _library.ReadMediaFiles(token);
        var unindexed = files.Where(pair => !index.Media.ContainsKey(pair.Key)).Select(pair => new CatalogTreeNode(
            new Guid(Convert.FromHexString(pair.Key[..32])), Path.GetFileNameWithoutExtension(pair.Value.Name),
            null, pair.Value, []));
        return TrackCatalog.Tree(index.Snapshot, files).Concat(unindexed)
            .OrderBy(node => node.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<(TrackCatalogDraft? Draft, CatalogTreeNode[] Related)> ReadRecordingDetailsAsync(
        TrackFile file, CancellationToken token)
    {
        var index = await ReadIndexAsync(token).ConfigureAwait(false);
        if (_library.Media.GetOwnedMediaKey(file) is not { } key || !index.Media.TryGetValue(key, out var current))
            return (null, []);
        var draft = TrackCatalog.Draft(current, index.Artists);
        var root = current;
        while (root.ParentId is { } parent) root = index.Recordings[parent];
        var family = new List<CatalogRecording>();
        var pending = new Stack<CatalogRecording>();
        pending.Push(root);
        while (pending.TryPop(out var record))
        {
            token.ThrowIfCancellationRequested();
            if (record.Id != current.Id && record.MediaKey is not null) family.Add(record);
            foreach (var child in index.Children[record.Id]) pending.Push(child);
        }
        if (family.Count == 0) return (draft, []);
        var files = _library.ReadMediaFiles(token);
        var related = new List<CatalogTreeNode>();
        foreach (var record in family)
        {
            if (!files.TryGetValue(record.MediaKey!, out var relatedFile)) continue;
            var display = index.Presentation[relatedFile.LocalPath!].Display;
            related.Add(new(record.Id, display.Title, display.Artist, relatedFile, []));
        }
        return (draft, related.OrderBy(record => record.Title, StringComparer.CurrentCultureIgnoreCase).ToArray());
    }
}

[JsonSerializable(typeof(TrackCatalogSnapshot))]
[JsonSerializable(typeof(TrackDisplayMetadata))]
internal sealed partial class CatalogStoreJson : JsonSerializerContext;
