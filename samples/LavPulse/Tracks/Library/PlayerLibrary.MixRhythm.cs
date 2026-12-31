using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class PlayerLibrary
{
    // At most one persisted manifest is read at a time; a limited backlog
    // covers realized rows without scheduling a whole library as it scrolls.
    private const int MaxMixRhythmReads = 8;
    private const int MaxMixRhythmEntries = 8192;
    private readonly SemaphoreSlim _mixRhythmReadSlot = new(1);
    private readonly Dictionary<string, MixRhythmRead> _mixRhythm = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private int _mixRhythmReads;

    private sealed class MixRhythmRead
    {
        public bool? Available { get; set; }
    }

    internal event Action? MixRhythmChanged;

    /// <summary>Returns already known evidence. Unknown tracks are inspected on a bounded background lane.</summary>
    internal bool ReadMixRhythm(TrackFile file)
    {
        lock (_cacheGate)
        {
            if (_prepared.TryGetValue(file, out var prepared) && prepared.Work.IsCompletedSuccessfully)
                return prepared.Work.Result.HasMixRhythm;
            if (file.LocalPath is not { } path || !store.HasAnalysis(file)) return false;
            if (_mixRhythm.TryGetValue(path, out var previous)) return previous.Available == true;
            if (_closing || lifetime.IsCancellationRequested || _mixRhythmReads >= MaxMixRhythmReads)
                return false;

            if (_mixRhythm.Count >= MaxMixRhythmEntries)
            {
                foreach (string key in _mixRhythm.Where(pair => pair.Value.Available.HasValue)
                             .Take(256).Select(pair => pair.Key).ToArray())
                    _mixRhythm.Remove(key);
            }
            var read = new MixRhythmRead();
            _mixRhythm.Add(path, read);
            _mixRhythmReads++;
            try
            {
                _ = TrackLibraryWork(() => Task.Run(() => ReadMixRhythmCoreAsync(file, path, read)));
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                _mixRhythm.Remove(path);
                _mixRhythmReads--;
            }
            return false;
        }
    }

    private async Task ReadMixRhythmCoreAsync(TrackFile file, string path, MixRhythmRead read)
    {
        bool available = false;
        try
        {
            await _mixRhythmReadSlot.WaitAsync(lifetime).ConfigureAwait(false);
            try
            {
                // Use the ordinary compute budget, never the interactive PCM lane.
                using var compute = await _analysisSlots.AcquireAuxiliaryAsync(lifetime).ConfigureAwait(false);
                var manifest = await store.ReadMixRhythmManifestAsync(file, lifetime).ConfigureAwait(false);
                if (manifest is not null)
                {
                    available = MixRhythmEvidence.HasSupportedRegion(manifest.Rhythm, manifest.TotalFrames);
                    if (reports is not null)
                    {
                        try
                        {
                            available = await reports.ReadMixRhythmAsync(Path.GetFileNameWithoutExtension(path),
                                manifest.ToWaveform(), available, lifetime).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // Match preparation: an unreadable optional report
                            // leaves the valid machine rhythm in effect.
                            System.Diagnostics.Debug.WriteLine(ex);
                        }
                    }
                }
            }
            finally { _mixRhythmReadSlot.Release(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally
        {
            lock (_cacheGate)
            {
                _mixRhythmReads--;
                // Analysis replacement, clear and accepted-grid changes
                // invalidate identities. An old read must not republish.
                if (_mixRhythm.TryGetValue(path, out var current) && ReferenceEquals(read, current))
                    current.Available = available;
            }

            // Refresh realized rows even if this read was superseded: newly
            // available backlog slots may belong to another visible track.
            NotifyMixRhythmChanged();
        }
    }

    internal void InvalidateMixRhythm(string? path)
    {
        lock (_cacheGate)
        {
            if (path is null) _mixRhythm.Clear();
            else _mixRhythm.Remove(path);
        }
        NotifyMixRhythmChanged();
    }

    private void NotifyMixRhythmChanged()
    {
        if (lifetime.IsCancellationRequested) return;
        try { MixRhythmChanged?.Invoke(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
}
