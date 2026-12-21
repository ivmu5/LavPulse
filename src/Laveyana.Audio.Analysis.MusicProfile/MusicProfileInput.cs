using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.MusicProfile;

/// <summary>Borrowed analysis data in canonical 48 kHz frame coordinates.
/// The caller must not mutate the source collections during analysis.</summary>
public readonly record struct MusicProfileInput(IReadOnlyList<WaveformPoint> Points, long TotalFrames, int FramesPerPoint)
{
    public TrackBeatGrid? Rhythm { get; init; }
    public TrackMusicalKey? MusicalKey { get; init; }
    public TrackMusicProfile? MusicProfile { get; init; }
}
