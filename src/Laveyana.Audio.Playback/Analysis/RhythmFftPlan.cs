using System.Numerics;

namespace Laveyana.Audio.Playback;

/// <summary>Shared immutable FFT plan; callers own their scratch arrays.
/// Different sample rates, windows and hop clocks remain separate.</summary>
internal sealed class RhythmFftPlan
{
    private readonly int _size;
    private readonly Complex[] _twiddle;
    private readonly int[] _reverse;

    internal RhythmFftPlan(int size)
    {
        if(size<2||(size&(size-1))!=0)throw new ArgumentOutOfRangeException(nameof(size));
        _size=size;
        _twiddle=Enumerable.Range(0,size/2)
            .Select(i=>Complex.FromPolarCoordinates(1,-Math.Tau*i/size)).ToArray();
        _reverse = new int[size];
        for (int i = 1; i < size; i++)
            _reverse[i] = (_reverse[i >> 1] >> 1) | ((i & 1) * (size / 2));
    }

    internal int Reverse(int index)=>_reverse[index];
    internal Complex Twiddle(int index) => _twiddle[index];

    /// <summary>Input is already in bit-reversed order. Preserve the exact
    /// original butterfly and arithmetic order for feature compatibility.</summary>
    internal void Transform(Span<Complex> buffer,CancellationToken token=default)
    {
        if(buffer.Length!=_size)throw new ArgumentException("FFT scratch size.",nameof(buffer));
        // Fuse pairs of radix-2 stages. Intermediate butterflies stay in
        // locals and still use the original twiddles and order of operations.
        int length = 2;
        for (; length <= _size / 2; length *= 4)
        {
            token.ThrowIfCancellationRequested();
            int quarter = length / 2, group = 2 * length, step = _size / group;
            for (int start = 0; start < _size; start += group)
                for (int j = 0; j < quarter; j++)
                {
                    int i = start + j, k = i + quarter;
                    Complex a = buffer[i], b = buffer[k] * _twiddle[j * step * 2];
                    Complex c = buffer[i + length], d = buffer[k + length] * _twiddle[j * step * 2];
                    Complex low = a + b, high = a - b;
                    Complex lowRotated = (c + d) * _twiddle[j * step];
                    Complex highRotated = (c - d) * _twiddle[(j + quarter) * step];
                    buffer[i] = low + lowRotated;
                    buffer[i + length] = low - lowRotated;
                    buffer[k] = high + highRotated;
                    buffer[k + length] = high - highRotated;
                }
            if (group == _size) return;
        }
        token.ThrowIfCancellationRequested();
        int half = _size / 2;
        for (int j = 0; j < half; j++)
        {
            Complex even = buffer[j], odd = buffer[j + half] * _twiddle[j];
            buffer[j] = even + odd;
            buffer[j + half] = even - odd;
        }
    }
}
