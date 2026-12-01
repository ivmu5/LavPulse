namespace Laveyana.Audio.Playback;

/// <summary>Measurements of the last successful analysis, not a PCM cache hit.
/// Stage timings are wall times; worker stages may overlap.</summary>
public sealed record TrackAnalysisRun(DateTimeOffset CompletedUtc, string AnalyzerVersion, string Mode,
    string Platform, string Architecture, bool ParallelKey, double? PreparationMs, TrackAnalysisTiming? Timing)
{
    internal static TrackAnalysisRun Capture(TrackWaveform waveform, string mode, bool parallelKey, double? elapsedMs) =>
        new(DateTimeOffset.UtcNow,
            typeof(TrackWaveform).Assembly.GetName().Version?.ToString() ?? "unknown",
            mode, System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            parallelKey, elapsedMs, waveform.Timing);
}
