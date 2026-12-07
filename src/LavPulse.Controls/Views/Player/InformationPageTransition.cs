namespace Laveyana.LavPulse.Controls;

/// <summary>Owner-thread activation with separate presentation and retirement.</summary>
internal sealed class InformationPageTransition(
    Action apply, Action rollback, Action commit, Action? abandon = null, Action? validate = null)
{
    private enum Phase { Prepared, Applying, Applied, RolledBack, Committed, Faulted }
    private Phase _phase;

    internal void Apply()
    {
        if (_phase != Phase.Prepared)
            throw new InvalidOperationException("The information activation has already been used.");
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
