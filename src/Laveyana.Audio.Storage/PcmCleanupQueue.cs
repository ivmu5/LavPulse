using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>Serial disk eviction with per-path dependencies and short-lived restore pins.
/// The supplied callback must enforce ownership. The caller excludes live PCM under its cache gate.</summary>
public sealed class PcmCleanupQueue(Action<TrackFile, string> evict)
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Action<TrackFile, string> _evict = evict ?? throw new ArgumentNullException(nameof(evict));
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _pins = new(Paths);
    private readonly Dictionary<string, Pending> _pending = new(Paths);
    private Task _tail = Task.CompletedTask;

    private sealed record Pending(TrackFile File, string Path)
    {
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>A snapshot of all scheduled deletion work, for shutdown only.</summary>
    public Task DrainSnapshot()
    {
        lock (_gate) return _tail;
    }

    /// <summary>Atomically pin a candidate or return its specific pending deletion.</summary>
    public IDisposable? TryPin(string pcm, out Task? cleanup)
    {
        string path = Path.GetFullPath(pcm);
        lock (_gate)
        {
            if (_pending.TryGetValue(path, out var item))
            {
                cleanup = item.Finished.Task;
                return null;
            }
            cleanup = null;
            _pins[path] = _pins.GetValueOrDefault(path) + 1;
            return new Pin(this, path);
        }
    }

    private sealed class Pin(PcmCleanupQueue owner, string path) : IDisposable
    {
        private PcmCleanupQueue? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Unpin(path);
    }

    private void Unpin(string path)
    {
        lock (_gate)
        {
            int remaining = _pins[path] - 1;
            if (remaining == 0) _pins.Remove(path);
            else _pins[path] = remaining;
        }
    }

    /// <summary>Called while the owner holds its cache gate and has excluded live PCM paths.</summary>
    public void Enqueue(IReadOnlyList<(TrackFile File, string Pcm)> tracks)
    {
        // Validate the entire batch before adding pending entries. A later invalid path
        // must not leave an earlier entry registered without a deletion task.
        var normalized = tracks.Select(item => (item.File, Path: Path.GetFullPath(item.Pcm))).ToArray();
        lock (_gate)
        {
            var accepted = new List<Pending>();
            foreach (var (file, path) in normalized)
            {
                if (_pins.ContainsKey(path) || _pending.ContainsKey(path)) continue;
                var item = new Pending(file, path);
                _pending.Add(path, item);
                accepted.Add(item);
            }
            if (accepted.Count == 0) return;
            Task previous = _tail;
            _tail = Task.Run(() => DeleteAsync(previous, accepted));
        }
    }

    private async Task DeleteAsync(Task previous, List<Pending> items)
    {
        try { await previous.ConfigureAwait(false); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        foreach (var item in items)
        {
            try { _evict(item.File, item.Path); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally
            {
                lock (_gate)
                {
                    _pending.Remove(item.Path);
                    item.Finished.TrySetResult();
                }
            }
        }
    }
}
