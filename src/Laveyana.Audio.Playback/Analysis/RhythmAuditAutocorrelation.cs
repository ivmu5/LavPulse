using System.Numerics;

namespace Laveyana.Audio.Playback;

/// <summary>Combines the scaled linear autocorrelations of real, zero-padded
/// bands from the same window. Scratch buffers are reused across windows.</summary>
internal sealed class RhythmAuditAutocorrelation
{
    internal const int Size=4096;
    private static readonly RhythmFftPlan Fft=new(Size);
    private readonly Complex[] _buffer = new Complex[Size];
    private readonly double[] _weightedPower = new double[Size / 2 + 1];
    private int _sampleCount;

    internal void Reset()
    {
        Array.Clear(_weightedPower);
        _sampleCount = 0;
    }

    internal void AddBand(ReadOnlySpan<double> samples, double scale, CancellationToken token,
        Span<double> spectralPower = default)
    {
        if (samples.IsEmpty || samples.Length > Size / 2 || spectralPower.Length > _weightedPower.Length ||
            !double.IsFinite(scale) || (_sampleCount > 0 && samples.Length != _sampleCount))
            throw new ArgumentException("Invalid autocorrelation band or window length.");
        token.ThrowIfCancellationRequested();
        Array.Clear(_buffer);
        for (int i = 0; i < samples.Length; i++)
            _buffer[Fft.Reverse(i)] = new Complex(samples[i], 0);
        Fft.Transform(_buffer, token);
        for (int k = 0; k < _weightedPower.Length; k++)
        {
            Complex value = _buffer[k];
            double power = value.Real * value.Real + value.Imaginary * value.Imaginary;
            _weightedPower[k] += power * scale;
            if (k < spectralPower.Length) spectralPower[k] += power;
        }
        _sampleCount = samples.Length;
    }

    internal void CopyCorrelation(Span<double> destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int end = Math.Min(_sampleCount, destination.Length);
        destination[end..].Clear();
        if (end == 0) return;

        // Inverse transformation is linear. The sum of the weighted band
        // powers is real and even, so the forward FFT divided by N gives
        // the same result as the inverse FFT.
        _buffer[0] = new Complex(_weightedPower[0], 0);
        _buffer[Fft.Reverse(Size / 2)] = new Complex(_weightedPower[Size / 2], 0);
        for (int k = 1; k < Size / 2; k++)
        {
            var power = new Complex(_weightedPower[k], 0);
            _buffer[Fft.Reverse(k)] = power;
            _buffer[Fft.Reverse(Size - k)] = power;
        }
        Fft.Transform(_buffer, token);
        for (int lag = 0; lag < end; lag++)
            destination[lag] = _buffer[lag].Real / Size;
    }
}
