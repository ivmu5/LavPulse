using Laveyana.Audio.Analysis.Rhythm;

namespace Laveyana.Audio.Playback;

/// <summary>Compatibility facade for existing waveform and rhythm consumers.</summary>
public static class TrackRhythmAnalyzer
{
    public static bool IsValid(TrackBeatGrid rhythm, long totalFrames) =>
        RhythmAnalyzer.IsValid(rhythm, totalFrames);

    internal static long WindowBoundary(int window, int stride, int hopFrames, long totalFrames) =>
        RhythmAnalyzer.WindowBoundary(window, stride, hopFrames, totalFrames);

    /// <summary>
    /// Supports synthetic/test waveforms and manually provided analysis. Regular MP3 scanning
    /// uses the much finer, independent 100 Hz PCM energy envelope instead.
    /// </summary>
    public static TrackBeatGrid Analyze(TrackWaveform waveform) => Analyze(waveform, default);

    /// <summary>Analyzes a saved or synthetic waveform with cooperative cancellation.</summary>
    public static TrackBeatGrid Analyze(TrackWaveform waveform, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(waveform);
        token.ThrowIfCancellationRequested();
        var energy = new RhythmEnergy[waveform.Points.Count];
        for (int i = 0; i < energy.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var point = waveform.Points[i];
            energy[i] = new(point.Low, point.Mid, point.High);
        }
        return AnalyzeEnergy(energy, waveform.FramesPerPoint, waveform.TotalFrames, token);
    }

    internal static TrackBeatGrid AnalyzeEnergy(IReadOnlyList<RhythmEnergy> energy, int framesPerHop,
        long totalFrames, CancellationToken cancellationToken = default, TrackRhythmTrace? trace = null) =>
        RhythmAnalyzer.AnalyzeEnergy(energy, framesPerHop, totalFrames, cancellationToken, trace);
}
