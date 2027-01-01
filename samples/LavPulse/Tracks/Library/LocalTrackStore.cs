using System.Collections.Concurrent;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

namespace Laveyana.LavPulse.Tracks;

/// <summary>Adapts local library storage to analysis and playback.</summary>
internal sealed partial class LocalTrackStore
{
    private readonly string _root;
    private readonly ContentAddressedMediaStore _media;
    private readonly ConcurrentDictionary<string, byte> _analyzed = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly QueueLibraryStore _queueStore;
    private readonly TrackCatalogStore _catalogStore;
    private readonly TrackAnalysisStore _analysisStore;
    private readonly PcmFileStore _pcmStore;
    private readonly SemaphoreSlim _analysisWrites = new(1);
    private string MediaDirectory => Path.Combine(_root, "media");
    public string PcmDirectory => _pcmStore.DirectoryPath;

    public LocalTrackStore(string root)
    {
        _root = Path.GetFullPath(root);
        _media = new(MediaDirectory);
        _queueStore = new(_root);
        _catalogStore = new(_queueStore);
        _analysisStore = new(_queueStore);
        _pcmStore = new(_queueStore);
    }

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

    public Task<TrackFile> CopyAsync(TrackFile file, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute = null) =>
        _media.CopyAsync(file, token, acquireCompute);

    public async Task<(TrackFile[] Tracks, TrackFile? Current)> ReadQueueAsync(CancellationToken token, int pcmLookahead = 1)
    {
        token.ThrowIfCancellationRequested();
        _analysisStore.DeleteObsoleteVersions(token);
        var restored = await _queueStore.RestoreAsync(token).ConfigureAwait(false);
        foreach (var file in restored.LibraryFiles.Concat(restored.Tracks))
        {
            token.ThrowIfCancellationRequested();
            if (_analysisStore.Exists(file)) _analyzed[file.LocalPath!] = 0;
        }
        var result = restored.Tracks;
        var current = restored.Current;
        // The previous process may have exited before its asynchronous eviction.
        // Keep only the saved current track and its configured successors.
        int start = current is null ? 0 : Array.IndexOf(result, current);
        // A missing/unreadable manifest is not evidence that every PCM is
        // unwanted. Keep it until a valid queue can establish the horizon.
        if (restored.CanPruneQueueCache)
        {
            var retained = new List<(TrackFile File, string Pcm)>();
            if (Directory.Exists(PcmDirectory))
            {
                foreach (var file in result.Skip(Math.Max(0, start)).Take(1 + Math.Clamp(pcmLookahead, 1, 20)))
                {
                    token.ThrowIfCancellationRequested();
                    if (await ReadAnalysisAsync(file, token).ConfigureAwait(false) is { } analysis &&
                        FindPcm(analysis) is { } pcm)
                        retained.Add((file, pcm));
                }
            }
            _pcmStore.CompleteStartupRecovery(retained, token);
        }
        return (result, current);
    }

    public Task SaveQueueAsync(StoredQueue queue) => _queueStore.SaveAsync(queue);

    public StoredQueue Snapshot(IReadOnlyList<TrackFile> tracks, TrackFile? current) =>
        _queueStore.Snapshot(tracks, current);

    internal Func<Task> CaptureQueueWrite(TrackFile[] tracks, TrackFile? current) =>
        _queueStore.CaptureWrite(tracks, current);

    public bool Remember(TrackFile file, StoredFolder[] folders)
    {
        bool added = _queueStore.Remember(file, folders);
        if (_analysisStore.Exists(file)) _analyzed.TryAdd(file.LocalPath!, 0);
        return added;
    }

    public int ForgetLibraryItem(string folderId, TrackFile? file) => _queueStore.ForgetLibraryItem(folderId, file);

    internal void ForgetAllLibraryMemberships(TrackFile file) => _queueStore.ForgetMedia(file);

    internal string MediaFolder => MediaDirectory;

    public StoredLibraryTrack[] LibrarySnapshot() => _queueStore.LibrarySnapshot();

    // Resolve only original media already owned by the user's library.
    internal TrackFile[] RecommendationFiles(CancellationToken token)
    {
        var result = new List<TrackFile>();
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var entry in _queueStore.LibrarySnapshot())
        {
            token.ThrowIfCancellationRequested();
            if (_queueStore.RestoreTrack(entry.Track) is { LocalPath: { } path } file && paths.Add(path))
                result.Add(file);
        }
        return result.ToArray();
    }

    internal (int Tracks, int KnownAnalyses, int RestoredPcm) DiagnosticCounts() =>
        (_queueStore.MembershipCount, _analyzed.Count, _pcmStore.UnclaimedCount);

    internal StoredTrack[] DiagnosticTracks(string query, int limit) => _queueStore.DiagnosticTracks(query, limit);

    internal (long Media, long Analysis, long Pcm, bool Partial) DiagnosticStorageBytes(CancellationToken token)
    {
        const int fileLimit = 20000;
        int remaining = fileLimit;
        long pcm = Measure(PcmDirectory), analysis = Measure(_analysisStore.DirectoryPath), media = Measure(MediaDirectory);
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

    public TrackFolderSource OpenLibrary(IReadOnlyList<StoredLibraryTrack> entries) => _queueStore.OpenLibrary(entries);

    private static bool ValidId(string? id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitUpper);
}
