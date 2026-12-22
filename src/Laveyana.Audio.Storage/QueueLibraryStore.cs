using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>Owns the queue manifest and library membership for one content-addressed library.
/// One instance per active library; the caller orders persistence with other library updates.</summary>
public sealed class QueueLibraryStore(string root)
{
    private readonly string _queuePath = Path.Combine(Path.GetFullPath(root), "queue.json");
    private readonly ContentAddressedMediaStore _media = new(Path.Combine(Path.GetFullPath(root), "media"));
    private readonly object _gate = new();
    private readonly Dictionary<(string Id, string Name, string Folder), StoredLibraryTrack> _library = new();

    internal string Root { get; } = Path.GetFullPath(root);
    internal ContentAddressedMediaStore Media => _media;

    public async Task<QueueRestoreResult> RestoreAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var manifest = await AtomicJsonFile.ReadAsync(_queuePath, QueueStoreJson.Default.StoredQueue, token).ConfigureAwait(false);
        var libraryFiles = new List<TrackFile>();
        foreach (var entry in manifest?.Library ?? manifest?.Tracks?.Select(track => new StoredLibraryTrack(track, [])).ToArray() ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (entry?.Track is not { } track || RestoreTrack(track) is not { } file || !ValidFolders(entry.Folders))
                continue;
            lock (_gate)
                _library.TryAdd((track.Id, track.Name, FolderKey(entry.Folders)), entry);
            libraryFiles.Add(file);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TrackFile>();
        TrackFile? current = null;
        bool complete = manifest?.Tracks is not null;
        foreach (var entry in manifest?.Tracks ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (entry is null || RestoreTrack(entry) is not { } file)
            {
                complete = false;
                continue;
            }
            if (!seen.Add(entry.Id)) continue;
            result.Add(file);
            if (entry.Id == manifest!.Current) current = file;
        }
        token.ThrowIfCancellationRequested();
        return new(result.ToArray(), current, libraryFiles.ToArray(),
            complete && (manifest!.Current is null || current is not null));
    }

    /// <summary>Writes the supplied snapshot. Keep its arrays unchanged until completion.
    /// The caller orders competing writes, e.g. through a single save queue.</summary>
    public Task SaveAsync(StoredQueue queue, CancellationToken token = default) =>
        AtomicJsonFile.WriteAsync(_queuePath, queue, QueueStoreJson.Default.StoredQueue, token);

    public StoredQueue Snapshot(IReadOnlyList<TrackFile> tracks, TrackFile? current) =>
        BuildSnapshot(tracks, current, LibrarySnapshot());

    /// <summary>Captures the queue and membership now, deferring projection and disk I/O until invoked.</summary>
    public Func<Task> CaptureWrite(TrackFile[] tracks, TrackFile? current)
    {
        StoredLibraryTrack[] library;
        lock (_gate) library = _library.Values.ToArray();
        // Internal membership records own their folder arrays. Capture the caller's array as well.
        var ownedTracks = (TrackFile[])tracks.Clone();
        return () => SaveAsync(BuildSnapshot(ownedTracks, current, library));
    }

    private StoredQueue BuildSnapshot(IReadOnlyList<TrackFile> tracks, TrackFile? current, StoredLibraryTrack[] library) =>
        new(tracks.Select(_media.Describe).ToArray(), current is null ? null : _media.Describe(current).Id, library);

    public bool Remember(TrackFile file, StoredFolder[] folders)
    {
        var track = _media.Describe(file);
        if (!ValidFolders(folders)) throw new ArgumentException("Invalid folder path.", nameof(folders));
        var owned = (StoredFolder[])folders.Clone();
        lock (_gate)
            return _library.TryAdd((track.Id, track.Name, FolderKey(owned)), new(track, owned));
    }

    public int ForgetLibraryItem(string folderId, TrackFile? file)
    {
        lock (_gate)
        {
            if (file is not null)
                return _library.Remove((_media.Describe(file).Id, file.Name, folderId)) ? 1 : 0;
            if (folderId.Length == 0) return 0;
            var entries = _library.Keys.Where(key => key.Folder.StartsWith(folderId, StringComparison.Ordinal)).ToArray();
            foreach (var entry in entries) _library.Remove(entry);
            return entries.Length;
        }
    }

    /// <summary>Removes aliases and folders for the same canonical media, even after the file is deleted.</summary>
    public void ForgetMedia(TrackFile file)
    {
        var track = _media.Describe(file);
        string extension = TrackFile.StorageExtension(track.Name);
        lock (_gate)
        {
            foreach (var key in _library.Keys.Where(k => k.Id == track.Id &&
                TrackFile.StorageExtension(k.Name) == extension).ToArray())
                _library.Remove(key);
        }
    }

    public StoredLibraryTrack[] LibrarySnapshot()
    {
        lock (_gate)
            return _library.Values.Select(entry => entry with { Folders = (StoredFolder[])entry.Folders.Clone() }).ToArray();
    }

    public int MembershipCount { get { lock (_gate) return _library.Count; } }

    public StoredTrack[] DiagnosticTracks(string query, int limit)
    {
        lock (_gate)
            return _library.Values.Select(entry => entry.Track)
                .Where(track => query.Length == 0 || track.Id.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    track.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .DistinctBy(track => track.Id).Take(limit).ToArray();
    }

    public TrackFolderSource OpenLibrary(IReadOnlyList<StoredLibraryTrack> entries)
    {
        var root = new LibraryFolder("", "Локальная медиатека");
        foreach (var entry in entries)
        {
            if (entry?.Track is not { } track || !ValidFolders(entry.Folders) ||
                RestoreTrack(track) is not { } file) continue;
            var folder = root;
            foreach (var segment in entry.Folders)
            {
                if (!folder.Children.TryGetValue(segment.Id, out var child))
                    folder.Children.Add(segment.Id, child = new(folder.Id + FolderPart(segment.Id), segment.Name));
                folder = child;
            }
            folder.Files.Add(file);
        }
        return root.AsSource();
    }

    public TrackFile? RestoreTrack(StoredTrack track) => _media.Restore(track);

    internal Dictionary<string, TrackFile> ReadMediaFiles(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        StoredTrack[] tracks;
        lock (_gate) tracks = _library.Values.Select(entry => entry.Track).ToArray();
        var files = new Dictionary<string, TrackFile>(StringComparer.Ordinal);
        foreach (var track in tracks)
        {
            token.ThrowIfCancellationRequested();
            if (RestoreTrack(track) is { } file)
                files.TryAdd(Path.GetFileName(file.LocalPath!), file);
        }
        return files;
    }

    private static bool ValidFolders(StoredFolder[]? folders) =>
        folders is not null && folders.All(folder => !string.IsNullOrEmpty(folder?.Id) && !string.IsNullOrEmpty(folder.Name));

    private static string FolderKey(IEnumerable<StoredFolder> folders) =>
        string.Concat(folders.Select(folder => FolderPart(folder.Id)));

    private static string FolderPart(string id) => $"{id.Length}:{id}";

    private sealed class LibraryFolder(string id, string name)
    {
        private Task<TrackFolder>? _listing;
        public string Id { get; } = id;
        private string Name { get; } = name;
        public List<TrackFile> Files { get; } = [];
        public Dictionary<string, LibraryFolder> Children { get; } = new(StringComparer.Ordinal);

        public TrackFolderSource AsSource() => new(Id, Name, ReadAsync);

        private Task<TrackFolder> ReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // The catalog snapshot is complete before AsSource is called. Size refreshes
            // and folder expansion can share the same sorted listing.
            return Volatile.Read(ref _listing) ?? LazyInitializer.EnsureInitialized(ref _listing, CreateListing);
        }

        private Task<TrackFolder> CreateListing() =>
            Task.FromResult(new TrackFolder(Name, Array.AsReadOnly(
                Files.OrderBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()))
            {
                Children = Array.AsReadOnly(Children.Values.OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(folder => folder.AsSource()).ToArray())
            });
    }

}
