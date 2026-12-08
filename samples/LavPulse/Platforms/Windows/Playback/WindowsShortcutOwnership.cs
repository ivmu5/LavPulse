using System;
using System.IO;

namespace Laveyana.LavPulse.WinUI;

internal static class WindowsShortcutOwnership
{
    internal static bool CanRefresh(string previousPath, string executable, string previousExecutableName)
    {
        string previousName = Path.GetFileName(previousPath);
        return !string.IsNullOrEmpty(previousName) &&
            (previousName.Equals(previousExecutableName, StringComparison.OrdinalIgnoreCase) ||
             previousName.Equals(Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase));
    }
}
