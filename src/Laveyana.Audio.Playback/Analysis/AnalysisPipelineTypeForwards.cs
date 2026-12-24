using System.Runtime.CompilerServices;

// Preserve the public analysis contracts for existing Playback consumers.
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackWaveform))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackRhythmAnalyzer))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackMusicProfileAnalyzer))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.MixCompatibilityAnalyzer))]
