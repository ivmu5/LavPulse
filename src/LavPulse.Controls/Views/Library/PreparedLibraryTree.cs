using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

/// <summary>A detached set of folder listings, ready for publication on the visual owner.</summary>
internal sealed class PreparedLibraryTree
{
    internal HashSet<string> Expanded { get; }
    internal Dictionary<string, TrackFolder> Listings { get; }

    private PreparedLibraryTree(HashSet<string> expanded, Dictionary<string, TrackFolder> listings)
        => (Expanded, Listings) = (expanded, listings);

    /// <summary>Reads the root and only expanded descendants, without touching live state.</summary>
    internal static async Task<PreparedLibraryTree> ReadAsync(TrackFolderSource root,
        IEnumerable<string> expanded, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var requested = new HashSet<string>(expanded, StringComparer.Ordinal);
        var listings = new Dictionary<string, TrackFolder>(StringComparer.Ordinal);
        var pending = new Stack<TrackFolderSource>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (listings.ContainsKey(folder.Id)) continue;
            var contents = await folder.ReadAsync(token).ConfigureAwait(false);
            // Providers may complete successfully despite cancellation.
            token.ThrowIfCancellationRequested();
            listings.Add(folder.Id, contents);
            if (!requested.Contains(folder.Id)) continue;
            for (int i = contents.Children.Count - 1; i >= 0; i--)
            {
                var child = contents.Children[i];
                if (requested.Contains(child.Id) && !listings.ContainsKey(child.Id))
                    pending.Push(child);
            }
        }
        token.ThrowIfCancellationRequested();
        return new(requested, listings);
    }
}
