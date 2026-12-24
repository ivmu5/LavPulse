namespace Laveyana.Audio.Playback;

public static class MixCompatibilityAnalyzer
{
    public static MixCompatibility Compare(TrackWaveform outgoing,long outFrame,TrackWaveform incoming,long inFrame)
    {
        ArgumentNullException.ThrowIfNull(outgoing);
        ArgumentNullException.ThrowIfNull(incoming);
        return global::Laveyana.Audio.Analysis.MusicProfile.MixCompatibilityAnalyzer.Compare(
            MusicProfileAdapter.From(outgoing), outFrame, MusicProfileAdapter.From(incoming), inFrame);
    }
}
