using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;
using Laveyana.Audio.Analysis.Scheduling;
using Laveyana.LavPulse.Controls;
using System.Collections.Concurrent;

namespace Laveyana.LavPulse.Tracks;

/// <summary>Holds the window's file selection and deduplicates background preparation requests.</summary>
internal sealed partial class PlayerLibrary(TrackPreparation preparation, LocalTrackStore store, CancellationToken lifetime,
    TrackReportStore? reports = null)
{
    private const long ArtworkBudgetBytes = 32L * 1024 * 1024;
    private const long ThumbnailBudgetBytes = 24L * 1024 * 1024;
    private readonly object _cacheGate = new();
    private bool _closing;
    private Task? _closeTask;
    private readonly Dictionary<string, TrackFile> _paths = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly HashSet<TrackFile> _files = [];
    // Populated by decoder continuations and read/evicted by the UI thread.
    private readonly ConcurrentDictionary<CachedTrack, TrackFile> _decodedFiles = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<TrackFile, long> _tagAccess = new();
    private readonly Dictionary<TrackFile, long> _thumbnailAccess = new();
    private long _access;
    private readonly PcmCleanupQueue _cacheCleanup = new(store.EvictPcm);
    private readonly Dictionary<TrackFile, Preparation> _prepared = new();
    private readonly Dictionary<TrackFile, int> _analyzing = new();
    private readonly HashSet<Task> _libraryWork = [];
    private readonly Dictionary<TrackFile, Task<TrackMetadata>> _metadata = new();
    private readonly Dictionary<TrackFile, Task<TrackMetadata>> _queueMetadata = new();
    private readonly SemaphoreSlim _thumbnailSlots = new(2);
    private readonly TrackOperationGates _trackGates = new();
    private TrackAnalysisSlots _analysisSlots => _computePolicy.Slots;
    private readonly SemaphoreSlim _metadataSlots = new(3);
    private readonly ComputeBudgetController _computePolicy = new(
        PlayerSettings.ResolveOrdinaryComputeBudget(PlayerSettings.DefaultComputeBudget));

    /// <summary>Adds playable files while retaining stable identities for the queue and cached tracks.</summary>
    public IReadOnlyList<TrackFile> Add(IEnumerable<TrackFile> files, IReadOnlyList<TrackFile> queue)
    {
        var added = new List<TrackFile>();
        var included = new HashSet<TrackFile>(queue);
        foreach (var file in files)
        {
            if (!TrackFile.IsSupportedAudio(file.Name)) continue;

            TrackFile canonical;
            if (file.LocalPath is { } path)
            {
                if (!_paths.TryGetValue(path, out var existing)) _paths.Add(path, existing = file);
                canonical = existing;
            }
            else
            {
                if (!_files.TryGetValue(file, out var existing)) _files.Add(existing = file);
                canonical = existing;
            }

            if (included.Add(canonical)) added.Add(canonical);
        }
        return added;
    }

    /// <summary>Prepares a track once. A failed import can be retried through the library.</summary>
    public Task<CachedTrack> PrepareAsync(TrackFile file) => PrepareAsync(file, default);

    public Task<CachedTrack> PrepareAsync(TrackFile file, CancellationToken selection)
    {
        lock (_cacheGate)
        {
            ThrowIfClosing();
            selection.ThrowIfCancellationRequested();
            if (!_prepared.TryGetValue(file, out var pending) ||
                (!pending.Work.IsCompletedSuccessfully &&
                 (pending.Token.IsCancellationRequested || pending.Work.IsFaulted || pending.Work.IsCanceled)))
            {
                var token = selection.CanBeCanceled ? selection : lifetime;
                var metadata = _metadata.GetValueOrDefault(file);
                // Neither the interactive deck nor PCM lookahead should wait behind
                // ordinary tag work: decode can read its own tags within the reserved lane.
                if (metadata?.IsCompletedSuccessfully != true)
                    metadata = null;
                pending = new(DecodeAndRestoreAcceptedGridAsync(file, metadata, token, pending?.Work), token);
                _prepared[file] = pending;
            }
            return selection.CanBeCanceled ? pending.Work.WaitAsync(selection) : pending.Work;
        }
    }

    private sealed record Preparation(Task<CachedTrack> Work, CancellationToken Token);

    public CachedTrack? GetPrepared(TrackFile file, bool forPlayback = false)
    {
        lock (_cacheGate)
        {
            if (!_prepared.TryGetValue(file, out var pending) || !pending.Work.IsCompletedSuccessfully) return null;
            return pending.Work.Result;
        }
    }

    public TrackFile? Find(CachedTrack track) =>
        _decodedFiles.TryGetValue(track, out var file) ? file : null;

    public bool IsPreparing(TrackFile file)
    {
        lock (_cacheGate)
            return _analyzing.ContainsKey(file) ||
                (_prepared.TryGetValue(file, out var pending) && !pending.Token.IsCancellationRequested && !pending.Work.IsCompleted);
    }

    public bool HasAnalysis(TrackFile file) => store.HasAnalysis(file);

    internal Task ClearDerivedAsync(TrackFile file, bool removeOriginal, CancellationToken token) =>
        TrackLibraryWork(() => ClearDerivedCoreAsync(file,removeOriginal,token));

    private async Task ClearDerivedCoreAsync(TrackFile file,bool removeOriginal,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime);
        token=linked.Token;
        using var gate=await _trackGates.AcquireAsync(file,token).ConfigureAwait(false);
        lock(_cacheGate)
        {
            ThrowIfClosing();
            if (_prepared.Any(entry => SameFile(entry.Key,file) &&
                (!entry.Value.Work.IsCompleted || entry.Value.Work.IsCompletedSuccessfully)) ||
                _decodedFiles.Values.Any(other=>SameFile(other,file)))
                throw new InvalidOperationException("Трек подготовлен для воспроизведения. Уберите его из очереди и дождитесь освобождения.");
            if (removeOriginal && (_metadata.Any(e=>SameFile(e.Key,file)&&!e.Value.IsCompleted) ||
                _queueMetadata.Any(e=>SameFile(e.Key,file)&&!e.Value.IsCompleted)))
                throw new InvalidOperationException("Дождитесь чтения метаданных трека.");
        }
        await store.ClearDerivedAsync(file,removeOriginal,token).ConfigureAwait(false);
        InvalidateMixRhythm(file.LocalPath);
        if (removeOriginal)
        {
            lock(_cacheGate)
            {
                foreach(var key in _metadata.Keys.Where(k=>SameFile(k,file)).ToArray())
                { _metadata.Remove(key); _tagAccess.Remove(key); }
                foreach(var key in _queueMetadata.Keys.Where(k=>SameFile(k,file)).ToArray())
                { _queueMetadata.Remove(key); _thumbnailAccess.Remove(key); }
            }
        }
    }

    private static bool SameFile(TrackFile a,TrackFile b) =>
        a.LocalPath is { } p && b.LocalPath is { } q
            ? string.Equals(p,q,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)
            : a==b;

    public void SetComputeBudget(int budget, bool playing = false) =>
        _computePolicy.Configure(PlayerSettings.ResolveOrdinaryComputeBudget(budget, playing), budget <= 0, playing);

    internal (long Revision, bool Automatic, bool Playing, int Ceiling, int Limit, bool Demand) ComputePressureSnapshot() =>
        _computePolicy.PressureSnapshot();

    internal (int Before, int After) ObserveComputePressure(long revision, double? cpu, bool audioPressure, bool valid) =>
        _computePolicy.ObservePressure(revision, cpu, audioPressure, valid, lifetime);

    internal (int Limit, Task? Changed) AnalysisParallelismSnapshot() =>
        _analysisSlots.ParallelismSnapshot();

    internal (int Budget, int OrdinaryActive, int Scans, int Preparations, int Auxiliary,
        int Helpers, int WaitingOrdinary, int WaitingPreparations, int WaitingPriority) ComputeUsageSnapshot() =>
        _analysisSlots.UsageSnapshot();

    // Export packaging is ordinary work; a lease must never enclose a call
    // to AnalyzeDiagnosticAsync, which acquires its own scan admission.
    internal ValueTask<IDisposable> AcquireExportComputeAsync(CancellationToken token) =>
        _analysisSlots.AcquireAuxiliaryAsync(token);

    internal ValueTask<IDisposable> AcquireBackgroundComputeAsync(CancellationToken token) =>
        _analysisSlots.AcquireAuxiliaryAsync(token);

    internal Task<T> RunCatalogWorkAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken token,
        bool prioritized = false) => TrackLibraryWork(() => RunCatalogWorkCoreAsync(work, token, prioritized));

    private async Task<T> RunCatalogWorkCoreAsync<T>(Func<CancellationToken, Task<T>> work,
        CancellationToken token, bool prioritized)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        return await Task.Run(async () =>
        {
            using var compute = await _analysisSlots.AcquireAuxiliaryAsync(linked.Token, prioritized).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            return await work(linked.Token).ConfigureAwait(false);
        }, linked.Token).ConfigureAwait(false);
    }

    public Task AnalyzeAsync(TrackFile file) =>
        TrackLibraryWork(() => ScanAsync(file, replaceAnalysis: false, lifetime, preferParallel: true));

    internal Task<TrackDiagnosticSnapshot> AnalyzeDiagnosticAsync(string path, CancellationToken token) =>
        TrackLibraryWork(() => AnalyzeDiagnosticCoreAsync(path, token));

    private async Task<TrackDiagnosticSnapshot> AnalyzeDiagnosticCoreAsync(string path, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        using var admission = await _analysisSlots.AcquireScanAsync(linked.Token).ConfigureAwait(false);
        return await preparation.AnalyzeDiagnosticAsync(path, linked.Token).ConfigureAwait(false);
    }

    internal event Action<TrackFile, TrackWaveform, TrackAnalysisRun>? AnalysisCompleted;
    internal event Action<TrackFile, Exception>? AnalysisFailed;
    internal event Action<TrackFile, double, bool>? AnalysisResourceWait;

    internal (int Prepared, int Analyzing, int BackgroundWork) DiagnosticWorkCounts()
    {
        lock (_cacheGate)
            return (_prepared.Count, _analyzing.Count, _libraryWork.Count);
    }

    public Task<bool> ScanLibraryTrackAsync(TrackFile file, bool replaceAnalysis, CancellationToken token) =>
        TrackLibraryWork(() => ScanAsync(file, replaceAnalysis, token));

    private void ThrowIfClosing()
    {
        lifetime.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_closing, this);
    }

    private T TrackLibraryWork<T>(Func<T> start) where T : Task
    {
        lock (_cacheGate)
        {
            ThrowIfClosing();
            T work = start();
            if (!work.IsCompleted)
            {
                _libraryWork.Add(work);
                _ = ForgetLibraryWorkAsync(work);
            }
            return work;
        }
    }

    private async Task ForgetLibraryWorkAsync(Task work)
    {
        try { await work.ConfigureAwait(false); }
        catch (Exception)
        {
            // The caller of the original task handles cancellations and errors.
        }
        finally { lock (_cacheGate) _libraryWork.Remove(work); }
    }

    private async Task<bool> ScanAsync(TrackFile file, bool replaceAnalysis, CancellationToken token,
        bool preferParallel = false)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        token = linked.Token;
        long waiting = System.Diagnostics.Stopwatch.GetTimestamp();
        IDisposable? admission = null;
        IDisposable? helper = null;
        bool scanning = false;
        try
        {
            // A waiting scan must not pin the track needed by the reserved
            // preparation lane, nor occupy compute while waiting for that track.
            admission = await _trackGates.AcquireScanAsync(_analysisSlots, file, token, preferParallel).ConfigureAwait(false);
            if (!replaceAnalysis && store.HasAnalysis(file))
            {
                AnalysisResourceWait?.Invoke(file, System.Diagnostics.Stopwatch.GetElapsedTime(waiting).TotalMilliseconds, true);
                return false;
            }
            AnalysisResourceWait?.Invoke(file, System.Diagnostics.Stopwatch.GetElapsedTime(waiting).TotalMilliseconds, false);
            helper = preferParallel ? _analysisSlots.TryAcquireHelper(Environment.ProcessorCount) : null;
            lock (_cacheGate) _analyzing[file] = _analyzing.GetValueOrDefault(file) + 1;
            scanning = true;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var analysis = await preparation.AnalyzeAsync(file.LocalPath!, token, parallelKey: helper is not null).ConfigureAwait(false);
            bool usedHelper = helper is not null;
            helper?.Dispose();
            helper = null;
            var run = TrackAnalysisRunCapture.Capture(analysis.Waveform, replaceAnalysis ? "Rescan" : "Scan", usedHelper,
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, typeof(PlayerLibrary).Assembly.GetName().Version?.ToString());
            await store.SaveAnalysisAsync(file, analysis.Waveform, analysis.Info, null, token, replaceAnalysis, run)
                .ConfigureAwait(false);
            InvalidateMixRhythm(file.LocalPath);
            AnalysisCompleted?.Invoke(file, analysis.Waveform, run);
            return true;
        }
        catch (Exception ex)
        {
            AnalysisFailed?.Invoke(file, ex);
            throw;
        }
        finally
        {
            if (scanning)
            {
                lock (_cacheGate)
                {
                    if (_analyzing[file] == 1) _analyzing.Remove(file);
                    else _analyzing[file]--;
                }
            }
            helper?.Dispose();
            admission?.Dispose();
        }
    }

    /// <summary>Limits simultaneous MP3 analysis on mobile while letting playback continue.</summary>
    private async Task<CachedTrack> DecodeAsync(TrackFile file, Task<TrackMetadata>? metadata,
        CancellationToken token, Task<CachedTrack>? previous)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        token = linked.Token;
        if (previous is not null)
        {
            // Wait for the superseded writer to finish cleaning its file before replacing its result.
            // Do not abandon the superseded task even if this selection is
            // cancelled: CloseAsync tracks the replacement, not its predecessor.
            try { return await previous.ConfigureAwait(false); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
            token.ThrowIfCancellationRequested();
        }

        TrackMetadata? tags = null;
        try
        {
            if (metadata is not null) tags = await metadata.WaitAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        long waiting = System.Diagnostics.Stopwatch.GetTimestamp();
        using var gate = await _trackGates.AcquireAsync(file, token).ConfigureAwait(false);
        await ReadStoredDisplayMetadataAsync(file, token).ConfigureAwait(false);
        var analysis = await store.ReadAnalysisAsync(file, token).ConfigureAwait(false);
        if (analysis is not null && store.PcmCandidate(analysis) is { } candidate)
        {
            // Reserve by actual PCM path (not TrackFile identity). An unrelated
            // deletion cannot delay this restore. If its own deletion already
            // won admission, wait only for that entry and recheck the disk.
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var pin = _cacheCleanup.TryPin(candidate, out var cleanup);
                if (cleanup is not null)
                {
                    await cleanup.WaitAsync(token).ConfigureAwait(false);
                    continue;
                }
                if (store.FindPcm(analysis) is not { } pcm) break;
                tags ??= await preparation.ReadMetadataAsync(file, token).ConfigureAwait(false);
                var cached = new CachedTrack(file.Name, pcm, analysis.ToWaveform(), tags, analysis.AudioInfo);
                PublishDecodedMetadata(cached, file);
                store.ClaimRestoredPcm(file);
                AnalysisResourceWait?.Invoke(file, System.Diagnostics.Stopwatch.GetElapsedTime(waiting).TotalMilliseconds, true);
                return cached;
            }
        }

        // Only a cache miss competes with background work for a decoder.
        using var compute = await _analysisSlots.AcquirePreparationAsync(token).ConfigureAwait(false);
        IDisposable? helper = null;
        try
        {
            AnalysisResourceWait?.Invoke(file, System.Diagnostics.Stopwatch.GetElapsedTime(waiting).TotalMilliseconds, false);
            helper = analysis is null ? _analysisSlots.TryAcquireHelper(Environment.ProcessorCount) : null;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var savedWaveform = analysis?.ToWaveform();
            var track = await preparation.ImportAsync(file, tags,
                savedWaveform is null ? null : (savedWaveform, analysis!.AudioInfo), token, parallelKey: helper is not null).ConfigureAwait(false);
            bool usedHelper = helper is not null;
            helper?.Dispose();
            helper = null;
            try
            {
                bool reused = savedWaveform is not null && ReferenceEquals(track.Waveform, savedWaveform);
                var run = reused ? null : TrackAnalysisRunCapture.Capture(track.Waveform, "Playback preparation", usedHelper,
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, typeof(PlayerLibrary).Assembly.GetName().Version?.ToString());
                await store.SaveAnalysisAsync(file, track.Waveform, track.AudioInfo, track.Path, token,
                    run: run, reuseAnalysis: reused).ConfigureAwait(false);
                if (run is not null)
                {
                    InvalidateMixRhythm(file.LocalPath);
                    AnalysisCompleted?.Invoke(file, track.Waveform, run);
                }
            }
            catch
            {
                track.Delete();
                throw;
            }
            PublishDecodedMetadata(track, file);
            store.ClaimRestoredPcm(file);
            return track;
        }
        catch (Exception ex)
        {
            AnalysisFailed?.Invoke(file, ex);
            throw;
        }
        finally
        {
            helper?.Dispose();
        }
    }

    private async Task<CachedTrack> DecodeAndRestoreAcceptedGridAsync(TrackFile file, Task<TrackMetadata>? metadata,
        CancellationToken token, Task<CachedTrack>? previous)
    {
        var track = await DecodeAsync(file, metadata, token, previous).ConfigureAwait(false);
        // Decoder admission and file-operation gates are released before
        // waiting for an independently persisted report.
        if (reports is null || file.LocalPath is not { } path) return track;
        try
        {
            // Restoration belongs to the completed prepared object, not to
            // an individual cancelled queue selection waiting on that object.
            await reports.RestoreAcceptedGridAsync(Path.GetFileNameWithoutExtension(path), track, lifetime)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // A damaged/unreadable report must not prevent PCM playback.
            track.TrySetAcceptedRhythm(null);
            System.Diagnostics.Debug.WriteLine("Could not restore accepted rhythm: " + ex.Message);
        }
        return track;
    }

    /// <summary>Waits for pending imports and leaves complete PCM caches available for the next launch.</summary>
    public Task CloseAsync()
    {
        lock (_cacheGate)
        {
            if (_closeTask is not null) return _closeTask;
            _closing = true;
            var tasks = _prepared.Values.Select(entry => (Task)entry.Work).Concat(_metadata.Values)
                .Concat(_queueMetadata.Values).Concat(_libraryWork).Append(_cacheCleanup.DrainSnapshot()).ToArray();
            return _closeTask = CloseCoreAsync(tasks);
        }
    }

    private async Task CloseCoreAsync(Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks);
        }
        catch (Exception)
        {
            // Failed imports clean up their own temporary files.
        }
        _metadataSlots.Dispose();
        _thumbnailSlots.Dispose();
        _mixRhythmReadSlot.Dispose();
    }
}


