namespace Laveyana.LavPulse.Controls;

/// <summary>A feedback action belongs to one wheel session and can be consumed only once.</summary>
internal sealed class FeedbackOverlaySelection
{
    private bool _attempted, _taken;
    private (string Reason, string? Detail)? _choice;

    internal void TryChoose(string reason, string? detail, Func<bool> close)
    {
        if (_attempted || _taken) return;
        _attempted = true;
        if (close()) _choice = (reason, detail);
    }

    internal (string Reason, string? Detail)? Take(bool closed)
    {
        if (_taken) return null;
        _taken = true;
        return closed ? _choice : null;
    }
}
