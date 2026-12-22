using Laveyana.Audio.Storage;

namespace Laveyana.LavPulse.Tracks;

/// <summary>LavPulse-specific root policy; the offline transfer implementation belongs to Storage.</summary>
internal static class LibraryStorageMigration
{
    /// <summary>Every selected drive/folder has an isolated LavPulse/library subdirectory.</summary>
    internal static string ResolveRoot(string defaultRoot, string? selectedDirectory) =>
        string.IsNullOrWhiteSpace(selectedDirectory) ? Path.GetFullPath(defaultRoot) :
            Path.Combine(Path.GetFullPath(selectedDirectory), "LavPulse", "library");

    internal static bool SamePath(string a, string b) => LibraryStorageTransfer.SamePath(a, b);
    internal static bool PathsOverlap(string a, string b) => LibraryStorageTransfer.PathsOverlap(a, b);

    public static Task MigrateAsync(string sourceRoot, string destinationRoot, CancellationToken cancellationToken = default) =>
        LibraryStorageTransfer.MigrateAsync(sourceRoot, destinationRoot, cancellationToken);

    internal static List<string> ValidateRegularTree(string root, CancellationToken token = default) =>
        LibraryStorageTransfer.ValidateRegularTree(root, token);

    internal static void Confirm(string destinationRoot) => LibraryStorageTransfer.Confirm(destinationRoot);
}
