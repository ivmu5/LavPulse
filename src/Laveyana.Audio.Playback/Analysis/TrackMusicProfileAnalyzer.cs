namespace Laveyana.Audio.Playback;

public static class TrackMusicProfileAnalyzer
{
    public static TrackMusicProfile Derive(TrackWaveform waveform, TrackMusicProfile? existing = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(waveform);
        return global::Laveyana.Audio.Analysis.MusicProfile.TrackMusicProfileAnalyzer.Derive(MusicProfileAdapter.From(waveform), existing, token);
    }
}
