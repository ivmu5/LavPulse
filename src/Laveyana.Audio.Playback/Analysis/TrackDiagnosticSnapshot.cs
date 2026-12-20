namespace Laveyana.Audio.Playback;

internal sealed record TrackDiagnosticSnapshot(TrackWaveform Waveform, TrackAudioInfo? Info,
    TrackRhythmTrace Trace);
