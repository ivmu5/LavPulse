using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

/// <summary>Owns the imported MP3 copies, queue manifest and versioned analysis data.</summary>
internal sealed partial class LocalTrackStore(string root)
{
    private readonly string _root = Path.GetFullPath(root);
    private readonly ConcurrentDictionary<string, byte> _analyzed = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (TrackFile File, string Pcm)> _restoredPcm =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly object _libraryGate = new();
    private readonly Dictionary<(string Id, string Name, string Folder), StoredLibraryTrack> _library = new();
    private readonly SemaphoreSlim _analysisWrites = new(1);
    private string MediaDirectory => Path.Combine(_root, "media");
    private string AnalysisDirectory => Path.Combine(_root, "analysis-v13");
    private string QueuePath => Path.Combine(_root, "queue.json");
    public string PcmDirectory => Path.Combine(_root, "pcm-v1");

    /// <summary>Resolve an imported original MP3, never a decoded PCM cache or arbitrary path.</summary>
    internal string ReportAudioPath(string id)
    {
        if (!ValidId(id)) throw new InvalidDataException("Некорректный ID оригинального аудиофайла.");
        foreach (string extension in TrackFile.StorageExtensions)
        {
            string path = Path.Combine(MediaDirectory, id + extension);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Оригинальный аудиофайл недоступен.");
    }
    public event Action<string>? TrackStorageChanged;

    public async Task<TrackFile> CopyAsync(TrackFile file, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        token.ThrowIfCancellationRequested();
        if (!TrackFile.IsSupportedAudio(file.Name)) throw new NotSupportedException("Формат аудио не поддерживается на этой платформе.");
        Directory.CreateDirectory(MediaDirectory);
        string temp = Path.Combine(MediaDirectory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            string id;
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            {
                id = Convert.ToHexString(await CopyAndHashAsync(file, stream, token, acquireCompute).ConfigureAwait(false));
                await stream.FlushAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }

            token.ThrowIfCancellationRequested();
            string path = MediaPath(id, file.Name);
            long size = new FileInfo(temp).Length;
            if (!File.Exists(path))
            {
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            // The new copy is content-addressed. Repair an existing truncated
            // copy without replacing healthy same-length duplicates on every import.
            if (File.Exists(temp) && new FileInfo(path).Length != size)
                File.Move(temp, path, overwrite: true);
            return TrackFile.FromPath(path) with { Name = file.Name, SizeBytes = size };
        }
        finally
        {
            CachedTrack.DeleteCacheFile(temp);
        }
    }

    private static async Task<byte[]> CopyAndHashAsync(TrackFile file, FileStream output, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute)
    {
        // Custom copy delegates still get a seekable destination and are hashed after writing.
        if (file.OpenCopySource is not { } open)
        {
            await file.CopyToAsync(output, token).ConfigureAwait(false);
            output.Position = 0;
            return await HashStreamAsync(output, null, token, acquireCompute).ConfigureAwait(false);
        }

        await using var source = await open().ConfigureAwait(false);
        return await HashStreamAsync(source, output, token, acquireCompute).ConfigureAwait(false);
    }

    private static async Task<byte[]> HashStreamAsync(Stream source, Stream? output, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Accumulate up to 128 KiB per admission even for short provider reads.
        // No compute lease covers provider reads, destination writes or flush.
        const int blockBytes = 128 * 1024;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(blockBytes);
        try
        {
            while (true)
            {
                int count = 0;
                while (count < blockBytes)
                {
                    int read = await source.ReadAsync(buffer.AsMemory(count, blockBytes - count), token).ConfigureAwait(false);
                    if (read == 0) break;
                    count += read;
                }
                if (count == 0) break;
                using (acquireCompute is null ? null : await acquireCompute(token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, count);
                }
                if (output is not null)
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (count < blockBytes) break;
            }
            token.ThrowIfCancellationRequested();
            return hash.GetHashAndReset();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public async Task<(TrackFile[] Tracks, TrackFile? Current)> ReadQueueAsync(CancellationToken token, int pcmLookahead = 1)
    {
        token.ThrowIfCancellationRequested();
        // Version 13 includes a global musical key estimate.
        // MP3s, queue and PCM cache remain intact; only previous analysis manifests are removed.
        foreach (string version in new[] { "analysis-v1", "analysis-v2", "analysis-v3", "analysis-v4", "analysis-v5", "analysis-v6", "analysis-v7", "analysis-v8", "analysis-v9", "analysis-v10", "analysis-v11", "analysis-v12" })
        {
            token.ThrowIfCancellationRequested();
            try { Directory.Delete(Path.Combine(_root, version), recursive: true); }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        var manifest = await ReadAsync(QueuePath, TrackStoreJson.Default.StoredQueue, token).ConfigureAwait(false);
        foreach (var entry in manifest?.Library ?? manifest?.Tracks?.Select(track => new StoredLibraryTrack(track, [])).ToArray() ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (entry?.Track is not { } track || RestoreTrack(track) is not { } file ||
                entry.Folders is null || entry.Folders.Any(folder => string.IsNullOrEmpty(folder?.Id) || string.IsNullOrEmpty(folder.Name)))
                continue;
            lock (_libraryGate)
                _library.TryAdd((track.Id, track.Name, FolderKey(entry.Folders)), entry);
            if (File.Exists(AnalysisPath(file))) _analyzed[file.LocalPath!] = 0;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TrackFile>();
        TrackFile? current = null;
        bool completeQueue = manifest?.Tracks is not null;
        foreach (var entry in manifest?.Tracks ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (entry is null || RestoreTrack(entry) is not { } file)
            {
                // A partially recoverable manifest cannot authorize destructive
                // pruning: an original may be temporarily unavailable.
                completeQueue = false;
                continue;
            }
            if (!seen.Add(entry.Id)) continue;
            result.Add(file);
            if (entry.Id == manifest!.Current) current = file;
            if (File.Exists(AnalysisPath(file))) _analyzed[file.LocalPath!] = 0;
        }
        // The previous process may have exited before its asynchronous eviction.
        // Keep only the saved current track and its configured successors.
        int start = current is null ? 0 : result.IndexOf(current);
        var retained = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        // A missing/unreadable manifest is not evidence that every PCM is
        // unwanted. Keep it until a valid queue can establish the horizon.
        if (completeQueue && (manifest!.Current is null || current is not null) &&
            Directory.Exists(PcmDirectory))
        {
            foreach (var file in result.Skip(Math.Max(0, start)).Take(1 + Math.Clamp(pcmLookahead, 1, 20)))
            {
                token.ThrowIfCancellationRequested();
                if (await ReadAnalysisAsync(file, token).ConfigureAwait(false) is { } analysis &&
                    FindPcm(analysis) is { } pcm)
                {
                    retained.Add(pcm);
                    _restoredPcm[file.LocalPath!] = (file, pcm);
                }
            }
            PrunePcm(retained, token);
        }
        return (result.ToArray(), current);
    }

    public Task SaveQueueAsync(StoredQueue queue) => WriteAsync(QueuePath, queue,
        TrackStoreJson.Default.StoredQueue, CancellationToken.None);

    public StoredQueue Snapshot(IReadOnlyList<TrackFile> tracks, TrackFile? current) =>
        BuildQueueSnapshot(tracks, current, LibrarySnapshot());

    internal Func<Task> CaptureQueueWrite(TrackFile[] tracks, TrackFile? current)
    {
        // The caller replaces the queue array on edits. Library records own
        // their folder arrays and are replaced or removed rather than mutated.
        StoredLibraryTrack[] library;
        lock (_libraryGate) library = _library.Values.ToArray();
        return () => SaveQueueAsync(BuildQueueSnapshot(tracks, current, library));
    }

    private StoredQueue BuildQueueSnapshot(IReadOnlyList<TrackFile> tracks, TrackFile? current, StoredLibraryTrack[] library) =>
        new(tracks.Select(file => new StoredTrack(Id(file), file.Name)).ToArray(),
            current is null ? null : Id(current), library);

    public bool Remember(TrackFile file, StoredFolder[] folders)
    {
        var track = new StoredTrack(Id(file), file.Name);
        if (File.Exists(AnalysisPath(file))) _analyzed.TryAdd(file.LocalPath!, 0);
        var owned = (StoredFolder[])folders.Clone();
        lock (_libraryGate)
            return _library.TryAdd((track.Id, track.Name, FolderKey(owned)), new(track, owned));
    }

    public int ForgetLibraryItem(string folderId, TrackFile? file)
    {
        lock (_libraryGate)
        {
            if (file is not null)
                return _library.Remove((Id(file), file.Name, folderId)) ? 1 : 0;
            if (folderId.Length == 0) return 0;

            var entries = _library.Keys.Where(key => key.Folder.StartsWith(folderId, StringComparison.Ordinal)).ToArray();
            foreach (var entry in entries) _library.Remove(entry);
            return entries.Length;
        }
    }

    internal void ForgetAllLibraryMemberships(TrackFile file) => ForgetMedia(file);

    private void ForgetMedia(TrackFile file)
    {
        string id=Id(file);
        lock(_libraryGate)
        {
            foreach(var key in _library.Keys.Where(k=>k.Id==id &&
                LibraryStorageMigration.SamePath(MediaPath(k.Id,k.Name),file.LocalPath!)).ToArray())
                _library.Remove(key);
        }
    }

    internal string MediaFolder => MediaDirectory;

    public StoredLibraryTrack[] LibrarySnapshot()
    {
        lock (_libraryGate)
            return _library.Values.Select(entry => entry with { Folders = (StoredFolder[])entry.Folders.Clone() }).ToArray();
    }

    internal (int Tracks, int KnownAnalyses, int RestoredPcm) DiagnosticCounts()
    {
        lock (_libraryGate)
            return (_library.Count, _analyzed.Count, _restoredPcm.Count);
    }

    internal StoredTrack[] DiagnosticTracks(string query, int limit)
    {
        lock (_libraryGate)
            return _library.Values.Select(entry => entry.Track)
                .Where(track => query.Length == 0 || track.Id.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    track.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .DistinctBy(track => track.Id).Take(limit).ToArray();
    }

    internal (long Media, long Analysis, long Pcm, bool Partial) DiagnosticStorageBytes(CancellationToken token)
    {
        const int fileLimit = 20000;
        int remaining = fileLimit;
        long pcm = Measure(PcmDirectory), analysis = Measure(AnalysisDirectory), media = Measure(MediaDirectory);
        return (media, analysis, pcm, remaining == 0);

        long Measure(string path)
        {
            long bytes = 0;
            if (!Directory.Exists(path) || remaining == 0) return bytes;
            foreach (var file in new DirectoryInfo(path).EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                try { bytes += file.Length; }
                catch (FileNotFoundException) { }
                if (--remaining == 0) break;
            }
            return bytes;
        }
    }

    public TrackFolderSource OpenLibrary(IReadOnlyList<StoredLibraryTrack> entries)
    {
        var root = new LibraryFolder("", "Локальная медиатека");
        foreach (var entry in entries)
        {
            if (RestoreTrack(entry.Track) is not { } file) continue;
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

    private TrackFile? RestoreTrack(StoredTrack track)
    {
        if (!ValidId(track.Id) || string.IsNullOrEmpty(track.Name) || !TrackFile.IsKnownAudio(track.Name)) return null;
        string path = MediaPath(track.Id, track.Name);
        var info = new FileInfo(path);
        return info.Exists ? TrackFile.FromPath(path) with { Name = track.Name, SizeBytes = info.Length } : null;
    }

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

    private string MediaPath(string id, string name) => Path.Combine(MediaDirectory, id + TrackFile.StorageExtension(name));
    private string AnalysisPath(TrackFile file) => Path.Combine(AnalysisDirectory, Id(file) + ".json");
    private static string Id(TrackFile file) => Path.GetFileNameWithoutExtension(file.LocalPath!);
    private static bool ValidId(string? id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitUpper);

    private static async Task<T?> ReadAsync<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                16 * 1024, FileOptions.Asynchronous);
            var value = await JsonSerializer.DeserializeAsync(stream, type, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return value;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static async Task WriteAsync<T>(string path, T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16 * 1024, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, value, type, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { CachedTrack.DeleteCacheFile(temporary); }
    }
}
