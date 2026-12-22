using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

namespace Laveyana.LavPulse.Tracks;

internal static class TrackAnalysisManifestExtensions
{
    internal static TrackWaveform ToWaveform(this TrackAnalysisManifest analysis) =>
        new(Array.AsReadOnly(analysis.Points), analysis.TotalFrames, analysis.FramesPerPoint)
        {
            Rhythm = analysis.Rhythm,
            MusicalKey = analysis.MusicalKey,
            MusicProfile = analysis.MusicProfile,
            Timing = analysis.LastAnalysis?.Timing,
            DecoderBackend = analysis.LastAnalysis?.DecoderBackend
        };
}
