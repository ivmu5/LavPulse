using Laveyana.Audio.Analysis.MusicProfile;

namespace Laveyana.Audio.Playback;

internal static class MusicProfileAdapter
{
    internal static MusicProfileInput From(TrackWaveform waveform) =>
        new(waveform.Points, waveform.TotalFrames, waveform.FramesPerPoint)
        {
            Rhythm = waveform.Rhythm,
            MusicalKey = waveform.MusicalKey,
            MusicProfile = waveform.MusicProfile
        };
}
