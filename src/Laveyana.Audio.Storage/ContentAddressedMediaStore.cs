using System.Buffers;
using System.Security.Cryptography;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>Imports lazy audio sources into a caller-owned media directory using canonical SHA-256 names.</summary>
public sealed class ContentAddressedMediaStore(string mediaDirectory)
{
    private readonly string _directory = Path.GetFullPath(mediaDirectory);

    /// <summary>Returns the canonical key for a path-backed file in this directory, without requiring it to exist.</summary>
    public string? GetOwnedMediaKey(TrackFile file)
    {
        if (file.LocalPath is not { } path || string.IsNullOrEmpty(file.Name) || !TrackFile.IsKnownAudio(file.Name))
            return null;
        string id = Path.GetFileNameWithoutExtension(path);
        if (!ValidId(id)) return null;
        string key = id + TrackFile.StorageExtension(file.Name);
        return LibraryStorageTransfer.SamePath(path, MediaPath(key)) ? key : null;
    }

    internal string MediaPath(string key) => Path.Combine(_directory, key);

    internal StoredTrack Describe(TrackFile file) =>
        GetOwnedMediaKey(file) is { } key
            ? new(key[..64], file.Name)
            : throw new ArgumentException("Track is not owned by this media directory.", nameof(file));

    internal TrackFile? Restore(StoredTrack track)
    {
        if (!ValidId(track.Id) || string.IsNullOrEmpty(track.Name) || !TrackFile.IsKnownAudio(track.Name)) return null;
        string path = MediaPath(track.Id + TrackFile.StorageExtension(track.Name));
        var info = new FileInfo(path);
        return info.Exists ? TrackFile.FromPath(path) with { Name = track.Name, SizeBytes = info.Length } : null;
    }

    private static bool ValidId(string? id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitUpper);

    public async Task<TrackFile> CopyAsync(TrackFile file, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        token.ThrowIfCancellationRequested();
        if (!TrackFile.IsSupportedAudio(file.Name)) throw new NotSupportedException("Формат аудио не поддерживается на этой платформе.");
        Directory.CreateDirectory(_directory);
        string temp = Path.Combine(_directory, $"{Guid.NewGuid():N}.tmp");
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
            string path = MediaPath(id + TrackFile.StorageExtension(file.Name));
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
            StorageFiles.TryDelete(temp);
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
}
