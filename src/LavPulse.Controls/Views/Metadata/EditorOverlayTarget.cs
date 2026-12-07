namespace Laveyana.LavPulse.Controls;

/// <summary>Validates an editor action against the original attached text block.</summary>
internal static class EditorOverlayTarget
{
    internal static bool IsCurrent(bool attached, int index, IReadOnlyList<string> tokens, string original) =>
        attached && index >= 0 && index < tokens.Count &&
        string.Equals(tokens[index], original, StringComparison.Ordinal);
}
