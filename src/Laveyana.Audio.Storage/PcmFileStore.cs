using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>Owns canonical PCM files and unclaimed startup caches in one local library.
/// Playback admission, decoding and the retention horizon are caller policies.</summary>
public sealed class PcmFileStore(QueueLibraryStore library)
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
    private readonly ContentAddressedMediaStore _media = library.Media;
    private readonly object _gate = new();
    private Dictionary<string, (TrackFile File, string Pcm)> _unclaimed = new(Paths);

    public string DirectoryPath { get; } = Path.Combine(library.Root, "pcm-v1");

    /// <summary>Resolves an owned basename without opening the file. This is a lexical ownership check.</summary>
    public string? ResolveReference(string? name) => IsOwnedName(name)
        ? Path.Combine(DirectoryPath, name!) : null;

    internal static bool IsOwnedName(string? name) => name is not null && name == Path.GetFileName(name) &&
        name.IndexOfAny(InvalidNameChars) < 0 && !name.Contains('\\') && !name.Contains('/') &&
        name.StartsWith("lavpulse-", StringComparison.Ordinal) && name.EndsWith(".pcm", StringComparison.Ordinal);

    public string RequireOwnedPath(string pcm)
    {
        string full = Path.GetFullPath(pcm);
        string? owned = ResolveReference(Path.GetFileName(full));
        if (owned is null || !LibraryStorageTransfer.SamePath(full, owned))
            throw new ArgumentException("PCM path is outside the managed cache.", nameof(pcm));
        return owned;
    }

    /// <summary>Resolves a candidate to pin before checking its length or opening a reader.</summary>
    public string? Candidate(string? name, long totalFrames) =>
        totalFrames > 0 && totalFrames <= long.MaxValue / CanonicalPcmFormat.Pcm16FrameBytes
            ? ResolveReference(name) : null;

    /// <summary>A cache miss includes inaccessible, missing or incomplete files.</summary>
    public string? Find(string? name, long totalFrames) =>
        Candidate(name, totalFrames) is { } path &&
        FileSize(path) == totalFrames * CanonicalPcmFormat.Pcm16FrameBytes ? path : null;

    /// <summary>Reports actual on-disk length, including a partial cache.</summary>
    public long? GetReferenceSize(string? name) =>
        ResolveReference(name) is { } path ? FileSize(path) : null;

    private static long? FileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Explicit removal from a manifest. Invalid references do not authorize any deletion.
    /// Other I/O errors propagate so the caller can retain dependent state or retry.</summary>
    public void DeleteReference(string? name)
    {
        if (ResolveReference(name) is not { } path) return;
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }

    /// <summary>Best-effort eviction after the caller has excluded active playback and pending restores.</summary>
    public void Evict(string path) => StorageFiles.TryDelete(RequireOwnedPath(path));

    /// <summary>Startup only: the caller has established a complete retention horizon and validated the
    /// retained PCM lengths. Validate every pair before pruning or replacing the unclaimed cache index.</summary>
    public void CompleteStartupRecovery(IReadOnlyList<(TrackFile File, string Pcm)> restored, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var index = new Dictionary<string, (TrackFile File, string Pcm)>(Paths);
        var retained = new HashSet<string>(Paths);
        foreach (var (file, pcm) in restored)
        {
            token.ThrowIfCancellationRequested();
            string key = _media.GetOwnedMediaKey(file) ??
                throw new ArgumentException("Track is not owned by this library.", nameof(restored));
            string path = RequireOwnedPath(pcm);
            if (index.TryGetValue(key, out var previous) && !Paths.Equals(previous.Pcm, path))
                throw new ArgumentException("One original cannot restore two PCM paths.", nameof(restored));
            retained.Add(path);
            index[key] = (file, path);
        }

        token.ThrowIfCancellationRequested();
        if (Directory.Exists(DirectoryPath))
        {
            foreach (string path in Directory.EnumerateFiles(DirectoryPath, "lavpulse-*.pcm"))
            {
                token.ThrowIfCancellationRequested();
                // Do not let a wildcard on a case-insensitive filesystem broaden ownership.
                if (ResolveReference(Path.GetFileName(path)) is { } owned && !retained.Contains(owned))
                    StorageFiles.TryDelete(owned);
            }
        }
        lock (_gate) _unclaimed = index;
    }

    public int UnclaimedCount { get { lock (_gate) return _unclaimed.Count; } }

    /// <summary>A prepared entry has assumed responsibility for this original's restored PCM.</summary>
    public void ClaimRestored(TrackFile file)
    {
        if (_media.GetOwnedMediaKey(file) is { } key)
        {
            lock (_gate) _unclaimed.Remove(key);
        }
    }

    /// <summary>The caller registers returned paths for eviction under its playback cache gate.</summary>
    public List<(TrackFile File, string Pcm)> TakeUnclaimed(IReadOnlyCollection<TrackFile> retained)
    {
        var removed = new List<(TrackFile File, string Pcm)>();
        lock (_gate)
        {
            if (_unclaimed.Count == 0) return removed;
            var keys = new HashSet<string>(retained.Select(_media.GetOwnedMediaKey).OfType<string>(), Paths);
            foreach (var item in _unclaimed)
            {
                if (keys.Contains(item.Key)) continue;
                removed.Add(item.Value);
                // Dictionary.Remove is allowed during enumeration on .NET Core 3.0+.
                _unclaimed.Remove(item.Key);
            }
            // Two manifests can refer to the same PCM. Retained originals and aliases
            // must keep it until their last unclaimed reference leaves the horizon.
            if (_unclaimed.Count > 0 && removed.Count > 0)
            {
                var protectedPaths = new HashSet<string>(_unclaimed.Values.Select(item => item.Pcm), Paths);
                removed.RemoveAll(item => protectedPaths.Contains(item.Pcm));
            }
        }
        return removed;
    }
}
