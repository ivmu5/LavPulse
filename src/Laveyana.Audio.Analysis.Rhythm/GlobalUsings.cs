// Migration alias keeps the existing 48 kHz rhythm math source-compatible
// with pending BeatGrid changes while eliminating its Playback dependency.
global using PlaybackFormat = Laveyana.Audio.CanonicalPcmFormat;
