using System.Collections.Concurrent;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class LocalTrackStore
{
    private readonly ConcurrentDictionary<string, TrackDisplayMetadata> _displayMetadata = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private string? DisplayMetadataPath(TrackFile file)
    {
        if (file.LocalPath is not { } path || !ValidId(Id(file)) ||
            !LibraryStorageMigration.SamePath(path, MediaPath(Id(file), file.Name))) return null;
        return Path.Combine(_root, "metadata-v1", Id(file) + TrackFile.StorageExtension(file.Name) + ".json");
    }

    internal TrackDisplayMetadata? GetDisplayMetadata(TrackFile file) =>
        GetCatalogDisplay(file) ?? (file.LocalPath is { } path && _displayMetadata.TryGetValue(path, out var value) ? value : null);

    internal async Task<TrackDisplayMetadata?> ReadDisplayMetadataAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (DisplayMetadataPath(file) is not { } path) return null;
        try { await ReadCatalogAsync(token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { System.Diagnostics.Debug.WriteLine(ex); }
        if (GetDisplayMetadata(file) is { } cached) return cached;
        var saved = await ReadAsync(path, TrackStoreJson.Default.TrackDisplayMetadata, token).ConfigureAwait(false);
        if (saved is not null && !string.IsNullOrWhiteSpace(saved.Title))
            _displayMetadata.TryAdd(file.LocalPath!, saved);
        return GetDisplayMetadata(file);
    }

    internal async Task SaveDisplayMetadataAsync(TrackFile file, TrackDisplayMetadata value, CancellationToken token)
    {
        if (DisplayMetadataPath(file) is not { } path || !File.Exists(file.LocalPath))
            throw new InvalidDataException("Трек не принадлежит локальной медиатеке.");
        if (string.IsNullOrWhiteSpace(value.Title)) throw new ArgumentException("Название не может быть пустым.");
        await WriteAsync(path, value, TrackStoreJson.Default.TrackDisplayMetadata, token).ConfigureAwait(false);
        _displayMetadata[file.LocalPath!] = value;
    }

    internal TrackMetadata ApplyDisplayMetadata(TrackFile file, TrackMetadata tags) =>
        GetDisplayMetadata(file) is { } value && (tags.Title != value.Title || tags.Artist != value.Artist || tags.TitleFromFileName)
            ? tags with { Title = value.Title, Artist = value.Artist, TitleFromFileName = false }
            : tags;

    private void ForgetDisplayMetadata(TrackFile file)
    {
        if (DisplayMetadataPath(file) is not { } path) return;
        CachedTrack.DeleteCacheFile(path);
        _displayMetadata.TryRemove(file.LocalPath!, out _);
    }
}
