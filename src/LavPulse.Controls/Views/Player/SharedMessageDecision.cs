namespace Laveyana.LavPulse.Controls;

/// <summary>A positive decision is valid only after the exact overlay has closed successfully.</summary>
internal sealed class SharedMessageDecision
{
    private bool _accepted;

    internal bool TryAccept(Func<bool> close)
    {
        if (_accepted) return false;
        _accepted = true;
        try
        {
            if (!close()) _accepted = false;
            return _accepted;
        }
        catch
        {
            _accepted = false;
            throw;
        }
    }

    internal bool IsAccepted(bool cleanProgrammaticClose) => _accepted && cleanProgrammaticClose;
}
