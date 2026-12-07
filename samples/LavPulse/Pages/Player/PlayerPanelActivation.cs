namespace Laveyana.LavPulse;

/// <summary>One reversible presentation change. The old panel stays alive until commit.</summary>
/// <remarks>Use on the visual owner. If restoration fails, neither panel is released because
/// the actual visual ownership is no longer known.</remarks>
internal sealed class PlayerPanelActivation<TPanel> : IDisposable where TPanel : class
{
    private enum State { Prepared, Applying, Applied, Restoring, Restored, Disposed }
    private State _state;
    private readonly TPanel? _previous, _next;
    private readonly Action<TPanel?> _present, _restore;
    private readonly Action<TPanel> _release;

    internal PlayerPanelActivation(TPanel? previous, TPanel? next,
        Action<TPanel?> present, Action<TPanel?> restore, Action<TPanel> release)
    {
        _previous = previous;
        _next = next;
        _present = present;
        _restore = restore;
        _release = release;
    }

    internal void Apply()
    {
        if (_state != State.Prepared) throw new InvalidOperationException("The panel transition was already attempted.");
        _state = State.Applying;
        _present(_next);
        _state = State.Applied;
    }

    internal void Rollback()
    {
        if (_state is State.Prepared or State.Restored) return;
        if (_state is not (State.Applying or State.Applied))
            throw new InvalidOperationException("The panel transition cannot be restored.");
        _state = State.Restoring;
        _restore(_previous);
        _state = State.Restored;
    }

    internal void ApplyOrRestore()
    {
        try { Apply(); }
        catch (Exception failure)
        {
            try { Rollback(); }
            catch (Exception rollback)
            {
                throw new AggregateException("Applying and restoring the panel both failed.", failure, rollback);
            }
            throw;
        }
    }

    public void Dispose()
    {
        var state = _state;
        _state = State.Disposed;
        if (ReferenceEquals(_previous, _next)) return;
        // The library calls activation disposal after commit or rollback. The current
        // synchronous path does the same via ApplyOrRestore and a using declaration.
        var retired = state switch
        {
            State.Applied => _previous,
            State.Prepared or State.Restored => _next,
            _ => null
        };
        if (retired is not null) _release(retired);
    }
}
