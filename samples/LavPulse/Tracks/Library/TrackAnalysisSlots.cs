namespace Laveyana.LavPulse.Tracks;

/// <summary>Bounds track scans and leaves a decoder slot available for PCM preparation.</summary>
internal sealed class TrackAnalysisSlots(int parallelism)
{
    private const int PreparationBurst = 3;
    private readonly object _gate = new();
    private readonly LinkedList<Waiter> _preparations = [];
    private readonly LinkedList<Waiter> _pendingScans = [];
    private int _parallelism = ValidateParallelism(parallelism);
    private TaskCompletionSource _parallelismChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _scans;
    private int _decoders;
    private int _preparationsAhead;
    private bool _helper;

    private sealed class Waiter
    {
        public Waiter(TrackAnalysisSlots owner, bool scan, CancellationToken token)
        {
            Owner = owner;
            Scan = scan;
            Token = token;
            Entry = new(this);
        }

        public TrackAnalysisSlots Owner { get; }
        public bool Scan { get; }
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

    public ValueTask AcquireAsync(bool scan, CancellationToken token)
    {
        Waiter waiter;
        lock (_gate)
        {
            if (token.IsCancellationRequested) return ValueTask.FromCanceled(token);
            if (_preparations.Count == 0 && _pendingScans.Count == 0 &&
                _decoders <= _parallelism && (!scan || _scans < _parallelism))
            {
                Admit(scan);
                return ValueTask.CompletedTask;
            }

            waiter = new(this, scan, token);
            (scan ? _pendingScans : _preparations).AddLast(waiter.Entry);
            AdmitWaiters();
        }

        return WaitForAdmissionAsync(waiter);
    }

    private static async ValueTask WaitForAdmissionAsync(Waiter waiter)
    {
        using var registration = waiter.Token.UnsafeRegister(static state =>
        {
            var item = (Waiter)state!;
            item.Owner.Cancel(item);
        }, waiter);
        await waiter.Ready.Task.ConfigureAwait(false);
    }

    private void Cancel(Waiter waiter)
    {
        lock (_gate)
        {
            if (waiter.Entry.List is not { } list) return; // admission has won
            list.Remove(waiter.Entry);
            waiter.Ready.TrySetCanceled(waiter.Token);
            if (_pendingScans.Count == 0) _preparationsAhead = 0;
            AdmitWaiters();
        }
    }

    private void AdmitWaiters()
    {
        while (_decoders <= _parallelism)
        {
            var scan = _scans < _parallelism ? _pendingScans.First : null;
            var preparation = _preparations.First;
            var next = preparation is not null && (scan is null || _preparationsAhead < PreparationBurst)
                ? preparation : scan;
            if (next is null) return;

            var waiter = next.Value;
            next.List!.Remove(next);
            if (waiter.Token.IsCancellationRequested)
            {
                waiter.Ready.TrySetCanceled(waiter.Token);
                if (_pendingScans.Count == 0) _preparationsAhead = 0;
                continue;
            }

            _preparationsAhead = !waiter.Scan && scan is not null ? _preparationsAhead + 1 : 0;
            Admit(waiter.Scan);
            waiter.Ready.TrySetResult();
        }
    }

    private void Admit(bool scan)
    {
        _decoders++;
        if (scan) _scans++;
    }

    // Optional second analysis lane; never wait for it or hold up a deck.
    // Keep it out of the reserved decoder slot accounting. At most one
    // helper can run per library, and crowded devices fall back to serial.
    public bool TryAcquireHelper(int processors)
    {
        lock (_gate)
        {
            if (_helper || _preparations.Count != 0 || processors < 2 ||
                _decoders >= Math.Max(2, processors - 1))
                return false;
            _helper = true;
            return true;
        }
    }

    public void ReleaseHelper()
    {
        lock (_gate)
        {
            if (!_helper) throw new InvalidOperationException("No analysis helper was acquired.");
            _helper = false;
        }
    }

    public void Release(bool scan)
    {
        lock (_gate)
        {
            if (scan ? _scans == 0 : _decoders == _scans)
                throw new InvalidOperationException("No matching decoder slot was acquired.");
            if (scan) _scans--;
            _decoders--;
            AdmitWaiters();
        }
    }
}
