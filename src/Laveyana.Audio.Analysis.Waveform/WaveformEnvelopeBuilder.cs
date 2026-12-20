using System.Numerics;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Waveform;

/// <summary>Bounded display envelope, with frame coordinates at the input sample rate.</summary>
public sealed record WaveformEnvelope(IReadOnlyList<WaveformPoint> Points, long TotalFrames, int FramesPerPoint);

/// <summary>Reduces peaks from a shared analysis pass without filtering or decoding the PCM again.</summary>
public sealed class WaveformEnvelopeBuilder
{
    private const int MaxPoints = 8192;
    private readonly List<WaveformPoint> _points = new();
    private int _framesPerPoint, _framesInPoint;
    private long _totalFrames;
    private Vector4 _peak;
    private WaveformEnvelope? _finished;

    public WaveformEnvelopeBuilder(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        _framesPerPoint = Math.Max(1, sampleRate / 25);
    }

    public int FramesRemaining => _framesPerPoint - _framesInPoint;

    /// <summary>Appends a finite nonnegative component-wise peak measured over count whole
    /// frames. Count must not exceed FramesRemaining; the caller can share the bands with rhythm.</summary>
    public void AppendPeak(Vector4 peak, int count)
    {
        if (_finished is not null) throw new InvalidOperationException("The envelope has already been finalized.");
        if (count <= 0 || count > FramesRemaining) throw new ArgumentOutOfRangeException(nameof(count));

        _peak = Vector4.Max(_peak, peak);
        _totalFrames = checked(_totalFrames + count);
        _framesInPoint += count;
        if (_framesInPoint != _framesPerPoint) return;

        _points.Add(WaveformBandFilter.ToPoint(_peak));
        _peak = Vector4.Zero;
        _framesInPoint = 0;
        if (_points.Count != MaxPoints) return;

        for (int i = 0; i < MaxPoints / 2; i++)
            _points[i] = _points[2 * i].Combine(_points[2 * i + 1]);
        _points.RemoveRange(MaxPoints / 2, MaxPoints / 2);
        _framesPerPoint = checked(_framesPerPoint * 2);
    }

    /// <summary>Includes the incomplete final interval; finalization is idempotent.</summary>
    public WaveformEnvelope Finish()
    {
        if (_finished is not null) return _finished;
        if (_framesInPoint > 0) _points.Add(WaveformBandFilter.ToPoint(_peak));
        return _finished = new WaveformEnvelope(_points.AsReadOnly(), _totalFrames, _framesPerPoint);
    }
}
