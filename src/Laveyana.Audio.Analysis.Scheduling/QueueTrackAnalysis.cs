using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Scheduling;

/// <summary>Prepares the current lookahead one track at a time, independently of the UI dispatcher.</summary>
public sealed class QueueTrackAnalysis(Func<TrackFile, bool> isPrepared, Func<TrackFile, Task> prepare,
    Action progress, CancellationToken lifetime,
    Func<TrackFile, bool>? isAnalyzed = null, Func<TrackFile, Task>? analyze = null)
{
    private readonly object _gate = new();
    private readonly Func<TrackFile, bool> _isPrepared = isPrepared ?? throw new ArgumentNullException(nameof(isPrepared));
    private readonly Func<TrackFile, Task> _prepare = prepare ?? throw new ArgumentNullException(nameof(prepare));
    private readonly Action _progress = progress ?? throw new ArgumentNullException(nameof(progress));
    private readonly HashSet<(TrackFile File, bool PreparePcm)> _failed = [];
    private readonly Dictionary<(TrackFile File, bool PreparePcm), int> _cancelled = [];
    private TrackFile[] _upcoming = [];
    private int _pcmLookahead;
    private int _analysisLookahead;
    private bool _allowed;
    private Task? _worker;

    public bool IsRunning
    {
        get { lock (_gate) return _worker is not null; }
    }

    public Task? Update(TrackFile[] upcoming, bool allowed, int pcmLookahead, int analysisLookahead)
    {
        ArgumentNullException.ThrowIfNull(upcoming);
        lock (_gate)
        {
            pcmLookahead = Math.Max(0, pcmLookahead);
            analysisLookahead = Math.Max(0, analysisLookahead);
            bool changed = !_upcoming.SequenceEqual(upcoming) ||
                _pcmLookahead != pcmLookahead || _analysisLookahead != analysisLookahead;
            // Own the queue snapshot; callers may reuse their array after Update.
            if (!_upcoming.SequenceEqual(upcoming)) _upcoming = (TrackFile[])upcoming.Clone();
            _pcmLookahead = pcmLookahead;
            _analysisLookahead = analysisLookahead;
            if (changed)
            {
                _failed.RemoveWhere(key => !upcoming.Contains(key.File));
                foreach (var key in _cancelled.Keys.Where(key => !upcoming.Contains(key.File)).ToArray())
                    _cancelled.Remove(key);
            }
            _allowed = allowed;
            if (_worker is not null || lifetime.IsCancellationRequested || FindNext().File is null) return null;

            return _worker = Task.Run(RunAsync);
        }
    }

    /// <summary>Release the completed worker after its owner has observed the result.
    /// A stale or incomplete task cannot release another worker. Call Update again
    /// after acknowledgment to catch queue changes during the worker's exit.</summary>
    public bool TryAcknowledgeCompletion(Task work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_gate)
        {
            if (!ReferenceEquals(_worker, work) || !work.IsCompleted) return false;
            _worker = null;
            return true;
        }
    }

    private (TrackFile? File, bool PreparePcm) FindNext()
    {
        if (!_allowed) return default;
        for (int i=0; i<Math.Min(_pcmLookahead,_upcoming.Length);i++)
        {
            var file=_upcoming[i];
            if (!_failed.Contains((file,true)) && !_isPrepared(file)) return (file, true);
        }
        // A failed compact scan must not block a later playable preparation, or vice versa.
        if (isAnalyzed is not null && analyze is not null)
            for (int i=0;i<Math.Min(_analysisLookahead,_upcoming.Length);i++)
            {
                var file=_upcoming[i];
                if (!_failed.Contains((file,false)) && !_isPrepared(file) && !isAnalyzed(file))
                    return (file, false);
            }
        return default;
    }

    private void NotifyProgress()
    {
        try { _progress(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Queue analysis progress: {ex}"); }
    }

    private async Task RunAsync()
    {
        while (!lifetime.IsCancellationRequested)
        {
            (TrackFile? File, bool PreparePcm) next;
            lock (_gate) next = FindNext();
            if (next.File is not { } file) return;
            var key = (File: file, PreparePcm: next.PreparePcm);

            try
            {
                var work = next.PreparePcm ? _prepare(file) : analyze!(file);
                if (!work.IsCompleted) NotifyProgress();
                await work.ConfigureAwait(false);
                lock (_gate)
                {
                    _cancelled.Remove(key);
                    // A completed task must publish its result before returning.
                    // Otherwise the same queue item would spin forever.
                    if (_upcoming.Take(next.PreparePcm ? _pcmLookahead : _analysisLookahead).Contains(file) &&
                        !(next.PreparePcm ? _isPrepared(file) : isAnalyzed!(file)))
                        _failed.Add(key);
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // Retry a superseded foreground decode, but do not spin
                // indefinitely on an independently cancelled provider.
                lock (_gate)
                {
                    if (_upcoming.Contains(file))
                    {
                        int count = _cancelled.GetValueOrDefault(key) + 1;
                        _cancelled[key] = count;
                        if (count >= 3) _failed.Add(key);
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (_upcoming.Contains(file)) _failed.Add(key);
                }
                System.Diagnostics.Debug.WriteLine($"Queue background analysis: {file.Name}: {ex}");
            }
            NotifyProgress();
            try
            {
                // Leave time for playback and other work between decodes.
                await Task.Delay(100, lifetime).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
