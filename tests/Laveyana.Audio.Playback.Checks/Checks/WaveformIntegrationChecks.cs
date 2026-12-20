using Laveyana.Audio;
using Laveyana.Audio.Analysis.Waveform;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckWaveformModule()
    {
        WaveformChecks.Run();
        var pcm = WaveformChecks.CreateFixture();
        var standalone = new StreamingWaveformAnalyzer(WaveformChecks.Rate);
        standalone.Add(pcm);
        var expected = standalone.Finish();
        var actual = TrackWaveform.Analyze(new ModuleFixtureSource(pcm), default);
        Require(actual.TotalFrames == expected.TotalFrames && actual.FramesPerPoint == expected.FramesPerPoint &&
            actual.Points.SequenceEqual(expected.Points),
            "Shared Playback analysis changed the standalone waveform envelope.");
        Require(Type.GetType("Laveyana.Audio.Playback.WaveformPoint, Laveyana.Audio.Playback") == typeof(WaveformPoint),
            "The legacy waveform point type did not resolve through Playback.");
    }

    private sealed class ModuleFixtureSource(float[] pcm) : IPcmSource
    {
        private int _offset;
        public int SampleRate => WaveformChecks.Rate;
        public int Read(Span<float> destination)
        {
            int count = Math.Min(246, Math.Min(destination.Length, pcm.Length - _offset)) & ~1;
            pcm.AsSpan(_offset, count).CopyTo(destination);
            _offset += count;
            return count / 2;
        }
    }
}
