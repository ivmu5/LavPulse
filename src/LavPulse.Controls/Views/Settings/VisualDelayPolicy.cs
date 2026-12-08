namespace Laveyana.LavPulse.Controls;

/// <summary>Additional delay beyond the already compensated device position.</summary>
internal static class VisualDelayPolicy
{
    internal static int Resolve(VisualDelayMode mode, int manual, int correction, int? residual) =>
        mode switch
        {
            VisualDelayMode.Off => 0,
            VisualDelayMode.Automatic => (int)Math.Clamp((long)Math.Clamp(residual ?? manual, 0, 1500) +
                Math.Clamp(correction, -1500, 1500), 0, 1500),
            _ => Math.Clamp(manual, 0, 1500)
        };

    // Both positions refer to the same AudioTrack stream. The playback head
    // wraps at 32 bits; use the signed modular difference, not total queued PCM.
    // The timestamp may describe a frame committed to future presentation.
    internal static int? EstimateResidual(uint head, long frame, long timestampNanos, long nowNanos, int sampleRate)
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
