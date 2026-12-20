using System.Numerics;

namespace Laveyana.Audio.Analysis.Waveform;

/// <summary>Standalone streaming waveform entry point. No rhythm analysis, decoder or UI required.</summary>
public sealed class StreamingWaveformAnalyzer
{
    private WaveformBandFilter _filter;
    private readonly WaveformEnvelopeBuilder _envelope;
    private bool _finished;

    public StreamingWaveformAnalyzer(int sampleRate)
    {
        _filter = new WaveformBandFilter(sampleRate);
        _envelope = new WaveformEnvelopeBuilder(sampleRate);
    }

    /// <summary>Consumes whole interleaved stereo frames. Nonfinite values become zero;
    /// finite values are clamped to [-1, 1]. Cancellation can interrupt between intervals.</summary>
    public void Add(ReadOnlySpan<float> pcm, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (_finished) throw new InvalidOperationException("The envelope has already been finalized.");
        if ((pcm.Length & 1) != 0) throw new ArgumentException("Incomplete stereo frame.", nameof(pcm));

        while (!pcm.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(pcm.Length / 2, _envelope.FramesRemaining);
            int samples = count * 2;
            Vector4 peak = Vector4.Zero;
            for (int i = 0; i < samples; i += 2)
                peak = Vector4.Max(peak, _filter.Process(Normalize(pcm[i]), Normalize(pcm[i + 1])));
            _envelope.AppendPeak(peak, count);
            pcm = pcm[samples..];
        }
    }

    public WaveformEnvelope Finish()
    {
        _finished = true;
        return _envelope.Finish();
    }

    private static float Normalize(float sample) => float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0f;
}
