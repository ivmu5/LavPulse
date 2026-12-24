using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Scheduling;

/// <summary>Serializes work by actual local storage path, including files
/// reconstructed independently by the library and the playback queue.</summary>
public sealed class TrackOperationGates
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _paths = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<TrackFile, Entry> _files = new(ReferenceEqualityComparer.Instance);

    public int ActiveKeys { get { lock (_gate) return _paths.Count + _files.Count; } }

    public async ValueTask<IDisposable> AcquireAsync(TrackFile file, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(file);
        token.ThrowIfCancellationRequested();
        var (path, entry) = Rent(file);

        bool acquired = false;
        try
        {
            await entry.Semaphore.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            token.ThrowIfCancellationRequested();
            return new Lease(this, file, path, entry);
        }
        catch
        {
            Release(file, path, entry, acquired);
            throw;
        }
    }

    private (string? Path, Entry Entry) Rent(TrackFile file)
    {
        string? path = file.LocalPath is { } local ? Path.GetFullPath(local) : null;
        Entry entry;
        lock (_gate)
        {
            if (path is not null)
            {
                if (!_paths.TryGetValue(path, out entry!)) _paths.Add(path, entry = new());
            }
            else if (!_files.TryGetValue(file, out entry!)) _files.Add(file, entry = new());
            entry.Users++;
        }
        return (path, entry);
    }

    private IDisposable? TryAcquire(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (path, entry) = Rent(file);
        bool acquired = false, transferred = false;
        try
        {
            acquired = entry.Semaphore.Wait(0, token);
            if (!acquired) return null;
            token.ThrowIfCancellationRequested();
            var lease = new Lease(this, file, path, entry);
            transferred = true;
            return lease;
        }
        finally
        {
            if (!transferred) Release(file, path, entry, acquired);
        }
    }

    // Never queue for ordinary compute while owning the track gate, or
    // queue for a busy track while owning ordinary compute. In either case
    // the reserved preparation lane must be free to make progress.
    public async ValueTask<IDisposable> AcquireScanAsync(TrackAnalysisSlots slots,
        TrackFile file, CancellationToken token, bool prioritized = false)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(file);
        while (true)
        {
            var compute = await slots.AcquireScanAsync(token, prioritized).ConfigureAwait(false);
            IDisposable? track = null;
            bool transferred = false;
            try
            {
                track = TryAcquire(file, token);
                if (track is not null)
                {
                    var lease = new ScanLease(compute, track);
                    transferred = true;
                    return lease;
                }
            }
            finally
            {
                if (!transferred)
                {
                    try { track?.Dispose(); }
                    finally { compute.Dispose(); }
                }
            }

            // Join the per-track wait without a compute lease. Re-enter
            // ordinary admission after the gate opens; do not hold it while waiting.
            using (await AcquireAsync(file, token).ConfigureAwait(false)) { }
        }
    }

    private sealed class ScanLease(IDisposable compute, IDisposable track) : IDisposable
    {
        private IDisposable? _track = track;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _track, null) is not { } lease) return;
            try { lease.Dispose(); }
            finally { compute.Dispose(); }
        }
    }

    private void Release(TrackFile file, string? path, Entry entry, bool acquired)
    {
        if (acquired) entry.Semaphore.Release();
        lock (_gate)
        {
            if (--entry.Users != 0) return;
            if (path is null) _files.Remove(file);
            else _paths.Remove(path);
            entry.Semaphore.Dispose();
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1);
        public int Users;
    }

    private sealed class Lease(TrackOperationGates owner, TrackFile file, string? path, Entry entry) : IDisposable
    {
        private TrackOperationGates? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(file, path, entry, acquired: true);
    }
}
