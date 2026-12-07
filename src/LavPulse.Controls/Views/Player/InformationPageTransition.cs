namespace Laveyana.LavPulse.Controls;

/// <summary>Separates reversible presentation from irreversible retirement of a page.</summary>
internal static class InformationPageTransition
{
    internal static void Execute(Action apply, Action rollback, Action commit)
    {
        try { apply(); }
        catch (Exception failure)
        {
            try { rollback(); }
            catch (Exception restore)
            {
                throw new AggregateException("Information page presentation and rollback both failed.", failure, restore);
            }
            throw;
        }

        // Do not roll back a successful transition because a completion callback
        // or resource retirement failed. Callers independently observe cleanup.
        commit();
    }

    internal static void AfterCommit(Action action)
    {
        try { action(); }
        catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
    }
}
