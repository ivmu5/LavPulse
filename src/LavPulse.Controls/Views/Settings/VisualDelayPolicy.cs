namespace Laveyana.LavPulse.Controls;

/// <summary>Additional delay beyond the already compensated device position.</summary>
public static class VisualDelayPolicy
{
    public static int Resolve(VisualDelayMode mode, int manual, int correction, int? residual) =>
        mode switch
        {
            VisualDelayMode.Off => 0,
            VisualDelayMode.Automatic => (int)Math.Clamp((long)Math.Clamp(residual ?? 0, 0, 1500) +
                Math.Clamp(correction, -1500, 1500), 0, 1500),
            _ => Math.Clamp(manual, 0, 1500)
        };

    // Both positions refer to the same AudioTrack stream. The playback head
    // wraps at 32 bits; use the signed modular difference, not total queued PCM.
    // The timestamp may describe a frame committed to future presentation.
    public static int? EstimateResidual(uint head, long frame, long timestampNanos, long nowNanos, int sampleRate)
    {
        if (sampleRate <= 0 || frame < 0 || timestampNanos <= 0) return null;
        double ageMs = ((double)nowNanos - timestampNanos) / 1_000_000;
        if (ageMs < -1500 || ageMs > 1000) return null;
        int difference = unchecked((int)(head - (uint)frame));
        double residual = difference * 1000.0 / sampleRate - ageMs;
        if (!double.IsFinite(residual) || residual < -50 || residual > 1500) return null;
        return Math.Clamp((int)Math.Round(residual / 10) * 10, 0, 1500);
    }
}

/// <summary>Route-scoped, bounded stabilization of additional presentation delay.</summary>
public sealed class VisualDelayEstimator
{
    private int _count;
    private int _older, _newer;
    private int _unconfirmed;
    private long _frame, _stamp;
    public int? RouteId { get; private set; }
    public int? Residual { get; private set; }
    public bool IsStable => _count == 3;
    public bool NeedsWarmup => !IsStable && (_count > 0 || _unconfirmed < 3);

    public void Reset()
    {
        RouteId = null;
        Residual = null;
        _count = _unconfirmed = 0;
        _frame = _stamp = 0;
    }

    public void SetRoute(int routeId)
    {
        if (RouteId == routeId) return;
        Reset();
        RouteId = routeId;
    }

    public void Observe(int routeId, long frame, long stamp, int? residual)
    {
        SetRoute(routeId);
        if (frame < 0 || stamp <= 0 || residual is not int value || value is < 0 or > 1500 ||
            (_count > 0 && (frame <= _frame || stamp <= _stamp)))
        {
            _count = 0;
        }
        else
        {
            _frame = frame;
            _stamp = stamp;
            if (_count >= 2)
            {
                // Three advancing observations reject a single noisy estimate.
                Residual = Math.Max(Math.Min(_older, _newer), Math.Min(Math.Max(_older, _newer), value));
                _count = 3;
                _unconfirmed = 0;
            }
            else
                _count++;
            _older = _newer;
            _newer = value;
        }

        // Briefly retain a confirmed estimate during a same-route dropout;
        // never retain it indefinitely if timestamps stop advancing.
        if (!IsStable && ++_unconfirmed >= 3)
        {
            Residual = null;
            _unconfirmed = 3;
        }
    }
}
