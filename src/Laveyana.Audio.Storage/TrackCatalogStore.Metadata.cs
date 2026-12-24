using System.Collections.Concurrent;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

public sealed partial class TrackCatalogStore
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly ConcurrentDictionary<string, TrackDisplayMetadata> _overrides = new(PathComparer);

    private string OverridePath(string key) => Path.Combine(_library.Root, "metadata-v1", key + ".json");

    public TrackDisplayMetadata? GetDisplayMetadata(string? mediaPath) =>
        GetCatalogDisplay(mediaPath) ??
        (mediaPath is not null && _overrides.TryGetValue(mediaPath, out var value) ? value : null);

    public async Task<TrackDisplayMetadata?> ReadDisplayMetadataAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_library.Media.GetOwnedMediaKey(file) is not { } key) return null;
        string mediaPath = _library.Media.MediaPath(key);
        if (Volatile.Read(ref _index) is not null && GetDisplayMetadata(mediaPath) is { } cached) return cached;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            try { await LoadLockedAsync(token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { System.Diagnostics.Debug.WriteLine(ex); }
            if (GetDisplayMetadata(mediaPath) is { } value) return value;
            var saved = await AtomicJsonFile.ReadAsync(OverridePath(key), CatalogStoreJson.Default.TrackDisplayMetadata, token)
                .ConfigureAwait(false);
            if (saved is null || string.IsNullOrWhiteSpace(saved.Title)) return null;
            _overrides[mediaPath] = saved;
            return saved;
        }
        finally { _gate.Release(); }
    }

    public async Task SaveDisplayMetadataAsync(TrackFile file, TrackDisplayMetadata value, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string key = RequireMediaKey(file, mustExist: true);
            if (string.IsNullOrWhiteSpace(value.Title)) throw new ArgumentException("Название не может быть пустым.", nameof(value));
            await AtomicJsonFile.WriteAsync(OverridePath(key), value, CatalogStoreJson.Default.TrackDisplayMetadata, token)
                .ConfigureAwait(false);
            _overrides[_library.Media.MediaPath(key)] = value;
        }
        finally { _gate.Release(); }
    }

    public long? GetDisplayMetadataSize(TrackFile file) =>
        _library.Media.GetOwnedMediaKey(file) is { } key ? FileSize(OverridePath(key)) : null;

    public long? GetCatalogSize() => FileSize(_catalogPath);

    private static long? FileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
