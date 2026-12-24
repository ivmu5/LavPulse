using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

string root = Path.Combine(Path.GetTempPath(), "lavpulse-storage-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var assembly = typeof(ContentAddressedMediaStore).Assembly;
    Require(assembly.GetReferencedAssemblies().All(a =>
        a.Name != "Laveyana.Audio.Playback" && a.Name != "Laveyana.LavPulse" &&
        !(a.Name?.StartsWith("Microsoft.Maui", StringComparison.Ordinal) ?? false)),
        "Storage depends on Playback, the application or MAUI.");
    await CheckMediaAsync(Path.Combine(root, "media"));
    await CheckJsonAsync(Path.Combine(root, "manifests", "queue.json"));
    await CheckTransferAsync(Path.Combine(root, "transfer"));
    await QueueLibraryChecks.RunAsync(Path.Combine(root, "queue-library"));
    await TrackCatalogStoreChecks.RunAsync(Path.Combine(root, "catalog"));
    await TrackAnalysisStoreChecks.RunAsync(Path.Combine(root, "analysis"));
    await PcmStorageChecks.RunAsync(Path.Combine(root, "pcm"));
    Console.WriteLine("OK: independent storage imports, atomic JSON, transfers, queue, catalog, display metadata, analysis manifests and PCM lifecycle.");
}
finally { Directory.Delete(root, recursive: true); }

static async Task CheckMediaAsync(string directory)
{
    var store = new ContentAddressedMediaStore(directory);
    byte[] bytes = Enumerable.Range(0, 300_003).Select(i => (byte)(i % 251)).ToArray();
    string expected = Convert.ToHexString(SHA256.HashData(bytes)) + ".mp3";
    int opens = 0, admissions = 0, active = 0;
    MemoryStream? opened = null;
    var file = TrackFile.FromStream("original.MP3", () =>
    {
        opens++;
        opened = new MemoryStream(bytes, writable: false);
        return Task.FromResult<Stream>(opened);
    });
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await ThrowsAsync<OperationCanceledException>(() => store.CopyAsync(file, cancelled.Token));
    Require(opens == 0 && !Directory.Exists(directory), "Pre-cancelled import touched the provider or disk.");

    var first = await store.CopyAsync(file, default, token =>
    {
        token.ThrowIfCancellationRequested();
        Require(active == 0, "Compute lease overlapped itself.");
        active++;
        admissions++;
        return ValueTask.FromResult<IDisposable>(new Lease(() => active--));
    });
    Require(opens == 1 && opened is { CanRead: false } && active == 0 && admissions == 3,
        "Streaming lifetime or compute block size changed.");
    Require(first.Name == file.Name && first.SizeBytes == bytes.Length &&
        first.LocalPath == Path.Combine(Path.GetFullPath(directory), expected) &&
        (await File.ReadAllBytesAsync(first.LocalPath!)).SequenceEqual(bytes),
        "Import name, canonical content ID, size or bytes changed.");

    var custom = new TrackFile("alias.mp3", async (destination, token) =>
    {
        Require(destination.CanSeek, "Custom copy lost its seekable destination.");
        await destination.WriteAsync(bytes.AsMemory(), token);
    });
    var alias = await store.CopyAsync(custom, default);
    Require(alias.LocalPath == first.LocalPath && alias.Name == "alias.mp3" &&
        Directory.GetFiles(directory).Length == 1, "Identical content no longer deduplicates.");

    await File.WriteAllBytesAsync(first.LocalPath!, [1]);
    await store.CopyAsync(file, default);
    Require((await File.ReadAllBytesAsync(first.LocalPath!)).SequenceEqual(bytes),
        "A truncated existing copy was not repaired.");

    var failing = new TrackFile("broken.mp3", async (destination, token) =>
    {
        await destination.WriteAsync(new byte[] { 1, 2 }, token);
        throw new IOException("test provider failure");
    });
    await ThrowsAsync<IOException>(() => store.CopyAsync(failing, default));
    using var during = new CancellationTokenSource();
    var interrupted = new TrackFile("cancel.mp3", async (destination, token) =>
    {
        await destination.WriteAsync(new byte[] { 3, 4 }, token);
        during.Cancel();
    });
    await ThrowsAsync<OperationCanceledException>(() => store.CopyAsync(interrupted, during.Token));
    await ThrowsAsync<NotSupportedException>(() => store.CopyAsync(file with { Name = "bad.exe" }, default));
    Require(Directory.GetFiles(directory).Select(Path.GetFileName).SequenceEqual([expected]),
        "Failed, cancelled or unsupported imports left extra media or temporary files.");
}

static async Task CheckJsonAsync(string path)
{
    var type = StorageCheckJson.Default.TestManifest;
    Require(await AtomicJsonFile.ReadAsync(path, type, default) is null, "Missing JSON is not a cache miss.");
    var first = new TestManifest("a", 1);
    await AtomicJsonFile.WriteAsync(path, first, type, default);
    byte[] original = await File.ReadAllBytesAsync(path);
    Require(await AtomicJsonFile.ReadAsync(path, type, default) == first, "Typed JSON round trip failed.");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await ThrowsAsync<OperationCanceledException>(() => AtomicJsonFile.WriteAsync(path, new TestManifest("b", 2), type, cancelled.Token));
    await ThrowsAsync<OperationCanceledException>(() => AtomicJsonFile.ReadAsync(path, type, cancelled.Token));
    Require((await File.ReadAllBytesAsync(path)).SequenceEqual(original), "Cancelled write changed the previous manifest.");
    var second = new TestManifest("longer record", 2);
    await AtomicJsonFile.WriteAsync(path, second, type, default);
    Require(await AtomicJsonFile.ReadAsync(path, type, default) == second &&
        Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1, "Replacement failed or left a temporary file.");
    await File.WriteAllTextAsync(path, "{ malformed");
    Require(await AtomicJsonFile.ReadAsync(path, type, default) is null, "Malformed JSON policy changed.");
}

static async Task CheckTransferAsync(string directory)
{
    string source = Path.Combine(directory, "source"), target = Path.Combine(directory, "target");
    Directory.CreateDirectory(Path.Combine(source, "media"));
    var original = new byte[] { 1, 3, 5, 7 };
    await File.WriteAllBytesAsync(Path.Combine(source, "media", "track.mp3"), original);
    await File.WriteAllTextAsync(Path.Combine(source, "queue.json"), "{}");
    Require(LibraryStorageTransfer.PathsOverlap(source, Path.Combine(source, "nested")) &&
        !LibraryStorageTransfer.PathsOverlap(source, target), "Path overlap detection changed.");
    await ThrowsAsync<InvalidOperationException>(() => LibraryStorageTransfer.MigrateAsync(source, Path.Combine(source, "nested")));

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await ThrowsAsync<OperationCanceledException>(() => LibraryStorageTransfer.MigrateAsync(source, target, cancelled.Token));
    Require(!Directory.Exists(target), "Cancelled transfer modified the destination.");
    string rejected = Path.Combine(directory, "non-empty");
    Directory.CreateDirectory(rejected);
    await File.WriteAllTextAsync(Path.Combine(rejected, "unrelated.txt"), "keep");
    await ThrowsAsync<IOException>(() => LibraryStorageTransfer.MigrateAsync(source, rejected));
    Require(File.Exists(Path.Combine(rejected, "unrelated.txt")), "Rejected transfer damaged unrelated files.");

    await LibraryStorageTransfer.MigrateAsync(source, target);
    string marker = Path.Combine(target, ".lavpulse-transfer-source");
    string media = Path.Combine(target, "media", "track.mp3");
    Require(File.Exists(marker) && File.Exists(Path.Combine(source, "queue.json")) &&
        (await File.ReadAllBytesAsync(media)).SequenceEqual(original), "Verified copy or original source was lost.");
    await File.WriteAllBytesAsync(media, [9, 9, 9, 9]);
    await LibraryStorageTransfer.MigrateAsync(source, target);
    Require((await File.ReadAllBytesAsync(media)).SequenceEqual(original), "Resume accepted a same-size corrupt file.");
    Require(File.Exists(Path.Combine(target, "queue.json")) &&
        !Directory.EnumerateFiles(target, "*.partial", SearchOption.AllDirectories).Any(),
        "Resume did not complete or left temporary files.");
    LibraryStorageTransfer.Confirm(target);
    Require(!File.Exists(marker) && Directory.Exists(source), "Confirmation removed more than the transfer marker.");
}

static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

internal sealed record TestManifest(string Name, int Revision);

[JsonSerializable(typeof(TestManifest))]
internal sealed partial class StorageCheckJson : JsonSerializerContext;

internal sealed class Lease(Action release) : IDisposable
{
    private Action? _release = release;
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
