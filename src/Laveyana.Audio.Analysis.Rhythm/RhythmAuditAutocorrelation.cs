using Laveyana.Audio;
using System.Numerics;

namespace Laveyana.Audio.Playback;

/// <summary>Combines the scaled linear autocorrelations of real, zero-padded
/// bands from the same window. Scratch buffers are reused across windows.</summary>
internal sealed class RhythmAuditAutocorrelation
{
    internal const int Size=4096;
    private static readonly RadixTwoFftPlan Fft=new(Size);
    private static readonly RadixTwoFftPlan HalfFft = new(Size / 2);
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
        Validate(samples.Length, scale, spectralPower.Length);
        token.ThrowIfCancellationRequested();
        Span<Complex> half = _buffer.AsSpan(0, Size / 2);
        half.Clear();
        // Pack even and odd samples of this real band into a half-size FFT.
        for (int i = 0; i < samples.Length; i += 2)
            half[HalfFft.Reverse(i / 2)] = new Complex(samples[i], i + 1 < samples.Length ? samples[i+1] : 0);
        HalfFft.Transform(half, token);
        double dc = half[0].Real + half[0].Imaginary;
        double nyquist = half[0].Real - half[0].Imaginary;
        AddPower(0, dc * dc, scale, spectralPower);
        AddPower(half.Length, nyquist * nyquist, scale, spectralPower);
        for (int k = 1; k < half.Length; k++)
        {
            var (even, odd) = Separate(half[k], half[half.Length-k]);
            AddPower(k, Power(even + Fft.Twiddle(k) * odd), scale, spectralPower);
        }
        _sampleCount = samples.Length;
    }

    internal void AddPair(ReadOnlySpan<double> first, double firstScale, ReadOnlySpan<double> second,
        double secondScale, CancellationToken token, Span<double> spectralPower = default)
    {
        Validate(first.Length, firstScale, spectralPower.Length);
        if (second.Length != first.Length || !double.IsFinite(secondScale))
            throw new ArgumentException("Invalid paired autocorrelation band.");
        token.ThrowIfCancellationRequested();
        Array.Clear(_buffer);
        for (int i = 0; i < first.Length; i++)
            _buffer[Fft.Reverse(i)] = new Complex(first[i], second[i]);
        Fft.Transform(_buffer, token);
        int last = Size / 2;
        for (int k = 1; k < last; k++)
        {
            var (a, b) = Separate(_buffer[k], _buffer[Size-k]);
            AddPower(k, Power(a), firstScale, spectralPower);
            AddPower(k, Power(b), secondScale, spectralPower);
        }
        for (int k = 0; k <= last; k += last)
        {
            Complex value = _buffer[k];
            AddPower(k, value.Real * value.Real, firstScale, spectralPower);
            AddPower(k, value.Imaginary * value.Imaginary, secondScale, spectralPower);
        }
        _sampleCount = first.Length;
    }

    private void Validate(int length, double scale, int powerLength)
    {
        if (length == 0 || length > Size / 2 || powerLength > _weightedPower.Length ||
            !double.IsFinite(scale) || (_sampleCount > 0 && length != _sampleCount))
            throw new ArgumentException("Invalid autocorrelation band or window length.");
    }

    private static (Complex First, Complex Second) Separate(Complex value, Complex mirror) =>
        (new((value.Real + mirror.Real) * .5, (value.Imaginary - mirror.Imaginary) * .5),
         new((value.Imaginary + mirror.Imaginary) * .5, (mirror.Real - value.Real) * .5));

    private static double Power(Complex value) => value.Real * value.Real + value.Imaginary * value.Imaginary;

    private void AddPower(int bin, double power, double scale, Span<double> raw)
    {
        _weightedPower[bin] += power * scale;
        if (bin < raw.Length) raw[bin] += power;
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
