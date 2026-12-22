namespace Laveyana.Audio.Playback;

/// <summary>Measurements of the last successful analysis. Stage wall times may overlap.</summary>
public sealed record TrackAnalysisRun(DateTimeOffset CompletedUtc, string AnalyzerVersion, string Mode,
    string Platform, string Architecture, bool ParallelKey, double? PreparationMs, TrackAnalysisTiming? Timing, string? DecoderBackend = null);
