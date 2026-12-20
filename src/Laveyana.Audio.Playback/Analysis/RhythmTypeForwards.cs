using System.Runtime.CompilerServices;

// Preserve the public result types and their existing namespaces for Playback consumers.
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackBeatGrid))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackTempoSection))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackTempoWindow))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackOnsetDiagnostic))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackBeatEstimate))]
[assembly: TypeForwardedTo(typeof(Laveyana.Audio.Playback.TrackRhythmHypothesis))]
