namespace Laveyana.Audio.Processing.Transitions;

/// <summary>Shapes the master across a native output run, without replacing or seeking either deck.</summary>
public sealed class TransportFadeSource : IPcmSource
{
    private const int NoPause = -1;
    private readonly IPcmSource _source;
    private readonly int _startFrames;
    private int _pauseFrames = NoPause;
    private int _startedFrames;
    private int _pausedFrames;
    private float _lastGain;
    private float _pauseStartGain;

    /// <summary>Wraps a stereo PCM source with fixed positive sample rate and a 0–3000 ms startup envelope.</summary>
    public TransportFadeSource(IPcmSource source, int startMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(source.SampleRate);
        _source = source;
        _startFrames = ToFrames(startMilliseconds);
        _lastGain = _startFrames == 0 ? 1 : 0;
    }

    public int SampleRate => _source.SampleRate;
    public int LastReadFrames { get; private set; }

    /// <summary>Requests an outgoing envelope once. Zero duration stops at the next block boundary.</summary>
    public bool RequestPause(int milliseconds) =>
        Interlocked.CompareExchange(ref _pauseFrames, ToFrames(milliseconds), NoPause) == NoPause;

    /// <summary>Applies the startup or pause envelope and returns only the frames that were consumed.</summary>
    public int Read(Span<float> destination)
    {
        int pause = Volatile.Read(ref _pauseFrames);
        int capacity = destination.Length / CanonicalPcmFormat.Channels;
        int requested = pause == NoPause ? capacity : Math.Min(capacity, pause - _pausedFrames);
        if (requested <= 0 || (pause != NoPause && _pausedFrames == 0 && _lastGain == 0))
        {
            return LastReadFrames = 0;
        }

        int read = _source.Read(destination[..(requested * CanonicalPcmFormat.Channels)]);
        if((uint)read>(uint)requested)
            throw new InvalidDataException("Invalid PCM frame count before transport fade.");
        if (pause == NoPause)
        {
            int fade = Math.Min(read, _startFrames - _startedFrames);
            for (int frame = 0; frame < fade; frame++)
            {
                float progress = _startFrames == 1 ? 1 : (float)(_startedFrames + frame) / (_startFrames - 1);
                ApplyGain(destination, frame, HyperbolicFade.GainsUnchecked(progress).Incoming);
            }
            _startedFrames += fade;
            if (read > fade)
            {
                _lastGain = 1;
            }
        }
        else
        {
            if (_pausedFrames == 0)
            {
                _pauseStartGain = _lastGain;
            }
            float firstProgress = (float)_pausedFrames / Math.Max(1, pause - 1);
            for (int frame = 0; frame < read; frame++)
            {
                float progress = pause == 1 ? 1 : read < requested
                    ? 1 - (1 - firstProgress) * (read - 1 - frame) / Math.Max(1, read - 1)
                    : (float)(_pausedFrames + frame) / (pause - 1);
                ApplyGain(destination, frame, _pauseStartGain * HyperbolicFade.GainsUnchecked(progress).Outgoing);
            }
            // A nonempty short tail has already been faded to silence. Do not
            // consume more audio or resurrect gain on a subsequent source read.
            _pausedFrames = read > 0 && read < requested ? pause : _pausedFrames + read;
        }

        return LastReadFrames = read;
    }

    private void ApplyGain(Span<float> destination, int frame, float gain)
    {
        int sample = frame * CanonicalPcmFormat.Channels;
        destination[sample] *= gain;
        destination[sample + 1] *= gain;
        _lastGain = gain;
    }

    private int ToFrames(int milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, 3000);
        long frames = (long)SampleRate * milliseconds / 1000;
        if (frames > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(milliseconds), "Fade exceeds the frame range.");
        return milliseconds == 0 ? 0 : (int)Math.Max(1, frames);
    }
}
