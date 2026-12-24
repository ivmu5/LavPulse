using System.Diagnostics;
using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Scheduling;

public enum AnalysisScanOutcome { Scanned, Skipped, Failed, Stopped }

public readonly record struct AnalysisScanResult(TrackFile File, AnalysisScanOutcome Outcome,
    long? BeforeBytes, long? AfterBytes, TimeSpan Elapsed);

public sealed class AnalysisScanBatch : IDisposable
{
    private readonly Func<(int Limit, Task? Changed)> _parallelism;
    private readonly object _gate = new();
    private readonly OwnedCancellation _stop;
    private bool _inRun;
    private bool _disposed;
    private readonly List<Scan> _running;

    public AnalysisScanBatch(int parallelism, CancellationToken lifetime)
        : this(FixedParallelism(parallelism), lifetime) { }

    /// <summary>Reads the admission policy and its change signal atomically from the owner.</summary>
    public AnalysisScanBatch(Func<(int Limit, Task? Changed)> parallelism, CancellationToken lifetime)
    {
        ArgumentNullException.ThrowIfNull(parallelism);
        _parallelism = parallelism;
        _running = [];
        _stop = new(lifetime);
    }

    private static Func<(int Limit, Task? Changed)> FixedParallelism(int parallelism)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1);
        return () => (parallelism, null);
    }

    public CancellationToken Token => _stop.Token;
    public void Skip(TrackFile file)
    {
        Scan? scan;
        lock (_gate)
            scan = _running.Find(item => ReferenceEquals(item.File, file) && !item.Work.IsCompleted);
        // Cancellation callbacks are external code and must not run under the registry lock.
        scan?.Cancellation.Cancel();
    }
    public void Stop() => _stop.Cancel();

    public async Task<(int Scanned, int Skipped, int Failed)> RunAsync(IReadOnlyList<TrackFile> files,
        Func<TrackFile, CancellationToken, Task<bool>> scan, Action<IReadOnlyList<TrackFile>, int, int> show,
        Action<TrackFile> completed,
        Func<TrackFile, CancellationToken, ValueTask<long?>>? measure = null,
        Action<AnalysisScanResult>? finishedRow = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(completed);
        var snapshot = files.ToArray();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_inRun) throw new InvalidOperationException("A scan batch is already running.");
            _inRun = true;
        }
        try
        {
            return await RunCoreAsync(snapshot, scan, show, completed, measure, finishedRow);
        }
        finally
        {
            bool retire;
            lock (_gate)
            {
                _inRun = false;
                retire = _disposed;
            }
            if (retire) _stop.Dispose();
        }
    }

    private async Task<(int Scanned, int Skipped, int Failed)> RunCoreAsync(IReadOnlyList<TrackFile> files,
        Func<TrackFile, CancellationToken, Task<bool>> scan, Action<IReadOnlyList<TrackFile>, int, int> show,
        Action<TrackFile> completed, Func<TrackFile, CancellationToken, ValueTask<long?>>? measure,
        Action<AnalysisScanResult>? finishedRow)
    {
        int next = 0;
        int scanned = 0;
        int skipped = 0;
        int failed = 0;
        try
        {
            while (true)
            {
                var (limit, changed) = _parallelism();
                ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
                while (_running.Count < limit && next < files.Count && !Token.IsCancellationRequested &&
                    changed?.IsCompleted != true)
                {
                    var file = files[next++];
                    var cancellation = new OwnedCancellation(Token);
                    var item = new Scan(file, cancellation, ScanAsync(file, scan, measure, cancellation.Token));
                    lock (_gate) _running.Add(item);
                }
                if (!Token.IsCancellationRequested)
                    show(_running.Select(item => item.File).ToArray(),
                        scanned + skipped + failed, files.Count);
                if (_running.Count == 0)
                {
                    if (next < files.Count && !Token.IsCancellationRequested) continue;
                    break;
                }

                // Wait for either actual completion or a budget change, without
                // polling. A reduced limit never cancels admitted scans.
                Task<AnalysisScanResult> work;
                if (next < files.Count && !Token.IsCancellationRequested && changed is not null)
                {
                    Task winner = await Task.WhenAny(_running.Select(item => (Task)item.Work).Append(changed));
                    if (ReferenceEquals(winner, changed)) continue;
                    work = (Task<AnalysisScanResult>)winner;
                }
                else
                    work = await Task.WhenAny(_running.Select(item => item.Work));

                int index = _running.FindIndex(item => ReferenceEquals(item.Work, work));
                var finished = _running[index];
                lock (_gate) _running.RemoveAt(index);
                finished.Cancellation.Dispose();
                var result = await work;
                switch (result.Outcome)
                {
                    case AnalysisScanOutcome.Scanned:
                        scanned++;
                        completed(finished.File);
                        break;
                    case AnalysisScanOutcome.Skipped: skipped++; break;
                    case AnalysisScanOutcome.Failed: failed++; break;
                }
                finishedRow?.Invoke(result);
            }
        }
        catch (Exception failure)
        {
            try { await DrainAbortedScansAsync(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup).Flatten(); }
            throw;
        }
        return (scanned, skipped, failed);
    }

    private async Task DrainAbortedScansAsync()
    {
        if (_running.Count == 0) return;
        try { Stop(); }
        finally
        {
            try { await Task.WhenAll(_running.Select(item => item.Work)); }
            finally
            {
                Scan[] remaining;
                lock (_gate)
                {
                    remaining = _running.ToArray();
                    _running.Clear();
                }
                foreach (var item in remaining) item.Cancellation.Dispose();
            }
        }
    }

    private async Task<AnalysisScanResult> ScanAsync(TrackFile file,
        Func<TrackFile, CancellationToken, Task<bool>> scan,
        Func<TrackFile, CancellationToken, ValueTask<long?>>? measure, CancellationToken token)
    {
        long? before = null, after = null;
        var watch = new Stopwatch();
        AnalysisScanOutcome outcome;
        try
        {
            token.ThrowIfCancellationRequested();
            before = await MeasureAsync(file, measure, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            watch.Start();
            outcome = await scan(file, token).ConfigureAwait(false)
                ? AnalysisScanOutcome.Scanned : AnalysisScanOutcome.Skipped;
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { outcome = AnalysisScanOutcome.Stopped; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { outcome = AnalysisScanOutcome.Skipped; }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            outcome = AnalysisScanOutcome.Failed;
        }
        finally { watch.Stop(); }

        // Measurements are best effort and never turn successful analysis into a failure.
        if (!token.IsCancellationRequested)
            after = await MeasureAsync(file, measure, token).ConfigureAwait(false);
        return new(file, outcome, before, after, watch.Elapsed);
    }

    private static async ValueTask<long?> MeasureAsync(TrackFile file,
        Func<TrackFile, CancellationToken, ValueTask<long?>>? measure, CancellationToken token)
    {
        if (measure is null) return null;
        try { return await measure(file, token).ConfigureAwait(false); }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    private sealed record Scan(TrackFile File, OwnedCancellation Cancellation, Task<AnalysisScanResult> Work);

    /// <summary>Request stop and retire the cancellation source after the active run drains.
    /// Await RunAsync to observe completion and callback failures.</summary>
    public void Dispose()
    {
        bool retire;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            retire = !_inRun;
        }
        if (retire) _stop.Dispose();
        else Stop();
    }

    // CancellationTokenSource.Dispose is not safe concurrently with Cancel.
    // Pin the source during a synchronous cancellation, defer retirement, and
    // invoke neither cancellation callbacks nor source disposal under the gate.
    private sealed class OwnedCancellation : IDisposable
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _source;
        private int _cancelling;
        private bool _retired;

        public OwnedCancellation(CancellationToken parent)
        {
            _source = CancellationTokenSource.CreateLinkedTokenSource(parent);
            Token = _source.Token;
        }

        public CancellationToken Token { get; }

        public void Cancel()
        {
            lock (_gate)
            {
                if (_retired) return;
                _cancelling++;
            }
            try { _source.Cancel(); }
            finally
            {
                bool release;
                lock (_gate) release = --_cancelling == 0 && _retired;
                if (release) _source.Dispose();
            }
        }

        public void Dispose()
        {
            bool release;
            lock (_gate)
            {
                if (_retired) return;
                _retired = true;
                release = _cancelling == 0;
            }
            if (release) _source.Dispose();
        }
    }
}
