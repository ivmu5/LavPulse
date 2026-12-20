using System.Numerics;
using System.Runtime.CompilerServices;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Waveform;

/// <summary>Stateful stereo peak and band-amplitude filter. Construct with a positive
/// sample rate, pass normalized finite samples, and keep the same instance across blocks.</summary>
public struct WaveformBandFilter
{
    private readonly float _bass, _treble;
    private BandFilter _left, _right;

    public WaveformBandFilter(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        _bass = FilterCoefficient(sampleRate, 220);
        _treble = FilterCoefficient(sampleRate, 2400);
    }

    /// <summary>Peak, low, mid and high amplitudes (maximum of both channels).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4 Process(float left, float right)
        => Vector4.Max(_left.Process(left, _bass, _treble), _right.Process(right, _bass, _treble));

    /// <summary>Measures one interval of interleaved stereo PCM16, retaining filter state.</summary>
    public WaveformPoint MeasurePcm16(ReadOnlySpan<short> block)
    {
        if ((block.Length & 1) != 0) throw new ArgumentException("Incomplete stereo frame.", nameof(block));
        Vector4 peak = Vector4.Zero;
        for (int index = 0; index < block.Length; index += 2)
            peak = Vector4.Max(peak, Process(block[index] / 32768f, block[index + 1] / 32768f));
        return ToPoint(peak);
    }

    internal static WaveformPoint ToPoint(Vector4 peak) => new(peak.X, peak.Y, peak.Z, peak.W);

    private static float FilterCoefficient(int sampleRate, int cutoffHz)
        => 1 - MathF.Exp(-MathF.Tau * cutoffHz / sampleRate);

    private struct BandFilter
    {
        private float _low;
        private float _lowAndMid;

        public Vector4 Process(float sample, float bass, float treble)
        {
            _low += bass * (sample - _low);
            _lowAndMid += treble * (sample - _lowAndMid);
            return Vector4.Abs(new Vector4(sample, _low, _lowAndMid - _low, sample - _lowAndMid));
        }
    }
}
