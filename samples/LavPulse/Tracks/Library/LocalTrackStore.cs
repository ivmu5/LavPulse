using System.Collections.Concurrent;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

namespace Laveyana.LavPulse.Tracks;

/// <summary>Owns the imported MP3 copies, queue manifest and versioned analysis data.</summary>
internal sealed partial class LocalTrackStore(string root)
{
    private readonly string _root = Path.GetFullPath(root);
    private readonly ContentAddressedMediaStore _media = new(Path.Combine(Path.GetFullPath(root), "media"));
    private readonly ConcurrentDictionary<string, byte> _analyzed = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (TrackFile File, string Pcm)> _restoredPcm =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly QueueLibraryStore _queueStore = new(root);
    private readonly SemaphoreSlim _analysisWrites = new(1);
    private string MediaDirectory => Path.Combine(_root, "media");
    private string AnalysisDirectory => Path.Combine(_root, "analysis-v13");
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

    public Task<TrackFile> CopyAsync(TrackFile file, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute = null) =>
        _media.CopyAsync(file, token, acquireCompute);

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
        var restored = await _queueStore.RestoreAsync(token).ConfigureAwait(false);
        foreach (var file in restored.LibraryFiles.Concat(restored.Tracks))
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(AnalysisPath(file))) _analyzed[file.LocalPath!] = 0;
        }
        var result = restored.Tracks;
        var current = restored.Current;
        // The previous process may have exited before its asynchronous eviction.
        // Keep only the saved current track and its configured successors.
        int start = current is null ? 0 : Array.IndexOf(result, current);
        var retained = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        // A missing/unreadable manifest is not evidence that every PCM is
        // unwanted. Keep it until a valid queue can establish the horizon.
        if (restored.CanPruneQueueCache &&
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
        if (File.Exists(AnalysisPath(file))) _analyzed.TryAdd(file.LocalPath!, 0);
        return added;
    }

    public int ForgetLibraryItem(string folderId, TrackFile? file) => _queueStore.ForgetLibraryItem(folderId, file);

    internal void ForgetAllLibraryMemberships(TrackFile file) => ForgetMedia(file);

    private void ForgetMedia(TrackFile file) => _queueStore.ForgetMedia(file);

    internal string MediaFolder => MediaDirectory;

    public StoredLibraryTrack[] LibrarySnapshot() => _queueStore.LibrarySnapshot();

    internal (int Tracks, int KnownAnalyses, int RestoredPcm) DiagnosticCounts() =>
        (_queueStore.MembershipCount, _analyzed.Count, _restoredPcm.Count);

    internal StoredTrack[] DiagnosticTracks(string query, int limit) => _queueStore.DiagnosticTracks(query, limit);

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

    public TrackFolderSource OpenLibrary(IReadOnlyList<StoredLibraryTrack> entries) => _queueStore.OpenLibrary(entries);

    private TrackFile? RestoreTrack(StoredTrack track) => _queueStore.RestoreTrack(track);

    private string MediaPath(string id, string name) => Path.Combine(MediaDirectory, id + TrackFile.StorageExtension(name));
    private string AnalysisPath(TrackFile file) => Path.Combine(AnalysisDirectory, Id(file) + ".json");
    private static string Id(TrackFile file) => Path.GetFileNameWithoutExtension(file.LocalPath!);
    private static bool ValidId(string? id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitUpper);

    private static Task<T?> ReadAsync<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        CancellationToken token) where T : class => AtomicJsonFile.ReadAsync(path, type, token);

    private static Task WriteAsync<T>(string path, T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken token) =>
        AtomicJsonFile.WriteAsync(path, value, type, token);

}
