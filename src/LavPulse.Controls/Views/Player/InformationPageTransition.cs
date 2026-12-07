using System.Threading;
#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
#endif

namespace Laveyana.LavPulse.Controls;

/// <summary>Owner-thread activation with separate presentation and retirement.</summary>
internal sealed class InformationPageTransition(
    Action apply, Action rollback, Action commit, Action? abandon = null, Action? validate = null,
    Func<bool>? hasBlockingOverlay = null)
{
    private enum Phase { Prepared, Applying, Applied, RolledBack, Committed, Faulted }
    private Phase _phase;

    internal void Apply()
    {
        if (_phase != Phase.Prepared)
            throw new InvalidOperationException("The information activation has already been used.");
        // A modal can open after CanLeave/Prepare on a different dispatcher
        // turn. Refuse before marking Apply started, so rollback never touches it.
        if (hasBlockingOverlay?.Invoke() == true)
            throw new InvalidOperationException("An overlay became active before the information transition.");
        validate?.Invoke();
        _phase = Phase.Applying;
        apply();
        _phase = Phase.Applied;
    }

    internal void Rollback()
    {
        if (_phase is Phase.RolledBack or Phase.Committed or Phase.Faulted) return;
        bool attempted = _phase != Phase.Prepared;
        // Never repeat uncertain visual restoration or candidate retirement.
        _phase = Phase.Faulted;
        if (attempted) rollback();
        else abandon?.Invoke();
        _phase = Phase.RolledBack;
    }

    internal void Commit()
    {
        if (_phase == Phase.Committed) return;
        if (_phase != Phase.Applied)
            throw new InvalidOperationException("Only a successfully applied information activation can commit.");
        _phase = Phase.Committed;
        commit();
    }

    internal void Execute()
    {
        try { Apply(); }
        catch (Exception failure)
        {
            try { Rollback(); }
            catch (Exception restore)
            {
                throw new AggregateException("Information page presentation and rollback both failed.", failure, restore);
            }
            throw;
        }
        // Never roll back because an irreversible retirement callback failed.
        Commit();
    }

    internal static void Execute(Action apply, Action rollback, Action commit) =>
        new InformationPageTransition(apply, rollback, commit).Execute();

    internal static void AfterCommit(Action action)
    {
        try { action(); }
        catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
    }
}


/// <summary>Owner-thread leave guard. Approval never closes a page or completes its result.</summary>
internal sealed class InformationDepartureGuard(Func<bool> isCurrent, Func<bool> hasChanges,
    Func<CancellationToken, Task<bool>> confirm)
{
    internal bool IsPending { get; private set; }

    internal async Task<bool> CanLeaveAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsPending || !isCurrent()) return false;
        if (!hasChanges()) return true;
        IsPending = true;
        try
        {
            bool accepted = await confirm(token);
            token.ThrowIfCancellationRequested();
            return accepted && isCurrent();
        }
        finally { IsPending = false; }
    }
}

#if LAVPULSE_OWNED_WORKSPACE
/// <summary>Adapts the reversible information presentation to the library commit contract.</summary>
internal sealed class InformationNavigationActivation(
    Laveyana.Maui.UI.Core.IUiDispatcher owner, InformationPageTransition transition, Action? afterCommit = null)
    : Laveyana.Maui.UI.Navigation.IUiNavigationActivation
{
    private bool _applied, _disposed;

    public ValueTask ApplyAsync(CancellationToken token) => owner.InvokeAsync(() =>
    {
        token.ThrowIfCancellationRequested();
        transition.Apply();
        _applied = true;
    }, token);

    public ValueTask RollbackAsync() => owner.InvokeAsync(() =>
    {
        _applied = false;
        transition.Rollback();
    });

    public ValueTask DisposeAsync() => owner.InvokeAsync(() =>
    {
        if (_disposed) return;
        _disposed = true;
        // The library calls Rollback on failed/cancelled apply, then always
        // disposes. A prepared but unapplied candidate must be abandoned too.
        if (_applied)
        {
            transition.Commit();
            if (afterCommit is not null) InformationPageTransition.AfterCommit(afterCommit);
        }
        else transition.Rollback();
    });
}
#endif
