using System.Text.Json;

namespace Laveyana.Audio.Storage;

/// <summary>Source-generated JSON I/O with same-directory temporary files and atomic replacement.
/// Callers serialize competing writes and decide how to recover missing or malformed manifests.</summary>
public static class AtomicJsonFile
{
    public static async Task<T?> ReadAsync<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var stream = OpenRead(path);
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

    internal static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete, 16 * 1024, FileOptions.Asynchronous);

    public static async Task WriteAsync<T>(string path, T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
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
        finally { StorageFiles.TryDelete(temporary); }
    }
}
