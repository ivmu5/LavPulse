namespace Laveyana.Audio.Playback;

internal static class TrackAnalysisRunCapture
{
    internal static TrackAnalysisRun Capture(TrackWaveform waveform, string mode, bool parallelKey, double? elapsedMs, string? buildVersion = null) =>
        new(DateTimeOffset.UtcNow,
            buildVersion ?? typeof(TrackPreparation).Assembly.GetName().Version?.ToString() ?? "unknown",
            mode, System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            parallelKey, elapsedMs, waveform.Timing, waveform.DecoderBackend);
}
