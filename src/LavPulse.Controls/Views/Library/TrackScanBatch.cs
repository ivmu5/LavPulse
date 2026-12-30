using System.Threading;
using Laveyana.Audio.Analysis.Scheduling;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public enum TrackScanOutcome { Scanned, Skipped, Failed, Stopped }

public readonly record struct TrackScanResult(TrackFile File, TrackScanOutcome Outcome,
    long? BeforeBytes, long? AfterBytes, TimeSpan Elapsed);

/// <summary>Compatibility facade for existing Controls consumers.</summary>
public sealed class TrackScanBatch : IDisposable
{
    private readonly AnalysisScanBatch _batch;

    public TrackScanBatch(int parallelism, CancellationToken lifetime) =>
        _batch = new(parallelism, lifetime);

    public TrackScanBatch(Func<(int Limit, Task? Changed)> parallelism, CancellationToken lifetime) =>
        _batch = new(parallelism, lifetime);

    public CancellationToken Token => _batch.Token;
    public void Skip(TrackFile file) => _batch.Skip(file);
    public void Stop() => _batch.Stop();

    public Task<(int Scanned, int Skipped, int Failed)> RunAsync(IReadOnlyList<TrackFile> files,
        Func<TrackFile, CancellationToken, Task<bool>> scan, Action<IReadOnlyList<TrackFile>, int, int> show,
        Action<TrackFile> completed,
        Func<TrackFile, CancellationToken, ValueTask<long?>>? measure = null,
        Action<TrackScanResult>? finishedRow = null) =>
        _batch.RunAsync(files, scan, show, completed, measure,
            finishedRow is null ? null : row => finishedRow(new(row.File, row.Outcome switch
            {
                AnalysisScanOutcome.Scanned => TrackScanOutcome.Scanned,
                AnalysisScanOutcome.Skipped => TrackScanOutcome.Skipped,
                AnalysisScanOutcome.Stopped => TrackScanOutcome.Stopped,
                _ => TrackScanOutcome.Failed
            }, row.BeforeBytes, row.AfterBytes, row.Elapsed)));

    public void Dispose() => _batch.Dispose();
}
