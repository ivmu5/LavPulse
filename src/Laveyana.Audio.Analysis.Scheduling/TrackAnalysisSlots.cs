namespace Laveyana.Audio.Analysis.Scheduling;

/// <summary>Coordinates library compute work while reserving one lane for PCM preparation.</summary>
public sealed class TrackAnalysisSlots(int parallelism)
{
    private const int PreparationBurst = 3;
    private const int PriorityBurst = 3;
    private readonly object _gate = new();
    private readonly LinkedList<Waiter> _preparations = [];
    private readonly LinkedList<Waiter> _ordinary = [];
    private readonly LinkedList<Waiter> _priority = [];
    private int _parallelism = ValidateParallelism(parallelism);
    private TaskCompletionSource _parallelismChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _scans;
    private int _decoders;
    private int _auxiliary;
    private int _preparationsAhead;
    private int _priorityAhead;
    private bool _helper;

    private enum WorkKind { Scan, Preparation, Auxiliary, Helper }

    private sealed class Waiter
    {
        public Waiter(TrackAnalysisSlots owner, WorkKind kind, CancellationToken token)
        {
            Owner = owner;
            Kind = kind;
            Token = token;
            Entry = new(this);
        }

        public TrackAnalysisSlots Owner { get; }
        public WorkKind Kind { get; }
        public CancellationToken Token { get; }
        public LinkedListNode<Waiter> Entry { get; }
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static int ValidateParallelism(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
        ArgumentOutOfRangeException.ThrowIfEqual(value, int.MaxValue);
        return value;
    }

    // A snapshot and its invalidation signal must be captured under the same lock.
    // The batch uses this only for presentation/dispatch; admission remains here.
    public (int Limit, Task? Changed) ParallelismSnapshot()
    {
        lock (_gate) return (_parallelism, _parallelismChanged.Task);
    }

    public void SetParallelism(int parallelism)
    {
        ValidateParallelism(parallelism);
        lock (_gate)
        {
            if (_parallelism == parallelism) return;
            _parallelism = parallelism;
            var previous = _parallelismChanged;
            _parallelismChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            AdmitWaiters();
            previous.TrySetResult();
        }
    }

    /// <summary>Acquire an ordinary scan lane. Dispose the returned lease exactly when work ends.</summary>
    public ValueTask<IDisposable> AcquireScanAsync(CancellationToken token, bool prioritized = false) =>
        AcquireAsync(WorkKind.Scan, token, prioritized);

    /// <summary>Acquire preparation admission, including the independent reserved PCM lane.</summary>
    public ValueTask<IDisposable> AcquirePreparationAsync(CancellationToken token) =>
        AcquireAsync(WorkKind.Preparation, token, prioritized: false);

    /// <summary>Acquire ordinary non-decoder compute (not provider I/O). Disposal is idempotent.</summary>
    public ValueTask<IDisposable> AcquireAuxiliaryAsync(CancellationToken token, bool prioritized = false) =>
        AcquireAsync(WorkKind.Auxiliary, token, prioritized);

    private sealed class Lease(TrackAnalysisSlots owner, WorkKind kind) : IDisposable
    {
        private TrackAnalysisSlots? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(kind);
    }

    // One preparation is outside the ordinary budget so PCM can be prepared
    // even during a live budget reduction. Additional preparations, scans,
    // helpers and auxiliary work compete for the same ordinary capacity.
    private int ActivePreparations => _decoders - _scans;
    private int OrdinaryUsage => _scans + _auxiliary + (_helper ? 1 : 0) +
        Math.Max(0, ActivePreparations - 1);

    private bool CanAdmit(WorkKind kind) =>
        OrdinaryUsage < _parallelism || (kind == WorkKind.Preparation && ActivePreparations == 0);

    public (int Budget, int OrdinaryActive, int Scans, int Preparations, int Auxiliary,
        int Helpers, int WaitingOrdinary, int WaitingPreparations, int WaitingPriority) UsageSnapshot()
    {
        lock (_gate)
            return (_parallelism, OrdinaryUsage, _scans, ActivePreparations, _auxiliary,
                _helper ? 1 : 0, _ordinary.Count, _preparations.Count, _priority.Count);
    }

    private ValueTask<IDisposable> AcquireAsync(WorkKind kind, CancellationToken token, bool prioritized)
    {
        Waiter waiter;
        lock (_gate)
        {
            if (token.IsCancellationRequested) return ValueTask.FromCanceled<IDisposable>(token);
            if (_preparations.Count == 0 && _ordinary.Count == 0 && _priority.Count == 0 && CanAdmit(kind))
            {
                Admit(kind);
                return ValueTask.FromResult<IDisposable>(new Lease(this, kind));
            }

            waiter = new(this, kind, token);
            (kind == WorkKind.Preparation ? _preparations : prioritized ? _priority : _ordinary).AddLast(waiter.Entry);
            AdmitWaiters();
        }

        return WaitForAdmissionAsync(waiter);
    }

    private static async ValueTask<IDisposable> WaitForAdmissionAsync(Waiter waiter)
    {
        using var registration = waiter.Token.UnsafeRegister(static state =>
        {
            var item = (Waiter)state!;
            item.Owner.Cancel(item);
        }, waiter);
        await waiter.Ready.Task.ConfigureAwait(false);
        return new Lease(waiter.Owner, waiter.Kind);
    }

    private void Cancel(Waiter waiter)
    {
        lock (_gate)
        {
            if (waiter.Entry.List is not { } list) return; // admission has won
            list.Remove(waiter.Entry);
            waiter.Ready.TrySetCanceled(waiter.Token);
            ResetBursts();
            AdmitWaiters();
        }
    }

    private void ResetBursts()
    {
        if (_ordinary.Count == 0) _priorityAhead = 0;
        if (_ordinary.Count == 0 && _priority.Count == 0) _preparationsAhead = 0;
    }

    private void AdmitWaiters()
    {
        while (true)
        {
            ResetBursts();
            var ordinary = CanAdmit(WorkKind.Scan) ? _ordinary.First : null;
            var priority = CanAdmit(WorkKind.Scan) ? _priority.First : null;
            var nonPreparation = priority is not null && (ordinary is null || _priorityAhead < PriorityBurst)
                ? priority : ordinary;
            var preparation = CanAdmit(WorkKind.Preparation) ? _preparations.First : null;
            // Do not defer the only reserved PCM lane behind an ordinary request.
            var next = preparation is not null && (ActivePreparations == 0 ||
                nonPreparation is null || _preparationsAhead < PreparationBurst)
                ? preparation : nonPreparation;
            if (next is null) return;

            var waiter = next.Value;
            next.List!.Remove(next);
            if (waiter.Token.IsCancellationRequested)
            {
                waiter.Ready.TrySetCanceled(waiter.Token);
                ResetBursts();
                continue;
            }

            if (waiter.Kind == WorkKind.Preparation)
                _preparationsAhead = nonPreparation is not null ? _preparationsAhead + 1 : 0;
            else
            {
                _preparationsAhead = 0;
                _priorityAhead = ReferenceEquals(next, priority) && ordinary is not null ? _priorityAhead + 1 : 0;
            }
            Admit(waiter.Kind);
            waiter.Ready.TrySetResult();
        }
    }

    private void Admit(WorkKind kind)
    {
        if (kind == WorkKind.Auxiliary)
        {
            _auxiliary++;
            return;
        }
        _decoders++;
        if (kind == WorkKind.Scan) _scans++;
    }

    // Optional second analysis lane: never wait for it or hold up a deck.
    // It now counts against the ordinary budget and cannot overtake queued work.
    public IDisposable? TryAcquireHelper(int processors)
    {
        lock (_gate)
        {
            if (_helper || _preparations.Count != 0 || _ordinary.Count != 0 || _priority.Count != 0 ||
                !CanAdmit(WorkKind.Auxiliary) || processors < 2 ||
                _decoders + _auxiliary >= Math.Max(2, processors - 1))
                return null;
            _helper = true;
            return new Lease(this, WorkKind.Helper);
        }
    }

    private void Release(WorkKind kind)
    {
        lock (_gate)
        {
            switch (kind)
            {
                case WorkKind.Helper:
                    if (!_helper) throw new InvalidOperationException("No analysis helper was acquired.");
                    _helper = false;
                    break;
                case WorkKind.Auxiliary:
                    if (_auxiliary == 0) throw new InvalidOperationException("No auxiliary slot was acquired.");
                    _auxiliary--;
                    break;
                case WorkKind.Scan:
                    if (_scans == 0) throw new InvalidOperationException("No scan slot was acquired.");
                    _scans--;
                    _decoders--;
                    break;
                case WorkKind.Preparation:
                    if (ActivePreparations == 0) throw new InvalidOperationException("No preparation slot was acquired.");
                    _decoders--;
                    break;
            }
            AdmitWaiters();
        }
    }
}
