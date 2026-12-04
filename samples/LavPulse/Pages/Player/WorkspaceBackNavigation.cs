namespace Laveyana.LavPulse;

internal static class WorkspaceBackNavigation
{
    public static bool TryBack(Func<bool> dismissTransientInput, Func<bool> goBackFromChild, Func<bool> goBackFromPanel) =>
        dismissTransientInput() || goBackFromChild() || goBackFromPanel();
}
