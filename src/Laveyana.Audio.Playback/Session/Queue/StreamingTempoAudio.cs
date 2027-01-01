namespace Laveyana.Audio.Playback;

/// <summary>Render-owned, bounded stereo WSOLA. All workspaces are allocated with the
/// voice. The native reader is filled only sequentially; its read-ahead cursor is
/// hidden behind the nominal audible cursor. Readiness never waits for prefetch.</summary>
internal sealed class StreamingTempoAudio
{
    private const int Channels = PlaybackFormat.Channels;
    private const int Rate = PlaybackFormat.SampleRate;
    private const int Hop = Rate / 50;
    private const int Grain = 2 * Hop;
    private const int Search = Rate / 200;
    private const int Capacity = 5 * Hop + PlaybackFormat.BlockFrames;
    private readonly float[] _input = new float[Capacity * Channels];
    private readonly float[] _tail = new float[Hop * Channels];
    private readonly float[] _output = new float[(PlaybackFormat.BlockFrames + Hop) * Channels];
    private readonly double[] _positions = new double[PlaybackFormat.BlockFrames + Hop];
    private readonly double[] _rates = new double[PlaybackFormat.BlockFrames + Hop];
    private long _inputStart;
    private int _inputCount, _pending;
    private double _audible, _generated, _rate, _speed;
    private bool _hasTail;
    internal double Speed => _speed;
    internal bool Starved { get; private set; }

    internal void Begin(CachedPcmSource source, long frame, double rate)
    {
        source.Reposition(frame);
        _inputStart = frame;
        _inputCount = _pending = 0;
        _audible = _generated = frame;
        _rate = _speed = rate;
        _hasTail = false;
    }

    internal long Remaining(long total, double goal) =>
        _pending + (long)Math.Ceiling(Math.Max(0, total - _generated) / Math.Max(.8, Math.Min(_rate, goal)));

    internal bool ReadyFor(CachedPcmSource source, DeckCursor cursor, int frames, double goal)
    {
        Starved = false;
        try
        {
            while (_pending < frames && _generated < cursor.Length)
                if (!Generate(source, cursor.Length, goal)) { Starved = true; return false; }
            return true;
        }
        finally { cursor.Report((long)Math.Round(_audible), cursor.Pending); }
    }

    internal int Read(CachedPcmSource source, DeckCursor cursor, Span<float> output, double goal)
    {
        _ = ReadyFor(source, cursor, output.Length / Channels, goal);
        int n = Math.Min(output.Length / Channels, _pending);
        if (n == 0) return 0;
        _output.AsSpan(0, n * Channels).CopyTo(output);
        _audible = _positions[n - 1];
        _speed = _rates[n - 1];
        _pending -= n;
        _output.AsSpan(n * Channels, _pending * Channels).CopyTo(_output);
        _positions.AsSpan(n, _pending).CopyTo(_positions);
        _rates.AsSpan(n, _pending).CopyTo(_rates);
        cursor.Report((long)Math.Round(_audible), cursor.Pending);
        return n;
    }

    private bool Generate(CachedPcmSource source, long total, double goal)
    {
        long expected = Math.Min(total - 1, (long)Math.Round(_generated));
        int discard = (int)Math.Clamp(expected - Search - _inputStart, 0, _inputCount);
        if (discard != 0)
        {
            _inputCount -= discard;
            _input.AsSpan(discard * Channels, _inputCount * Channels).CopyTo(_input);
            _inputStart += discard;
        }
        long required = Math.Min(total, expected + Search + Grain);
        while (_inputStart + _inputCount < required)
        {
            int read = (int)Math.Min(PlaybackFormat.BlockFrames, required - _inputStart - _inputCount);
            if (!source.ReadyFor(read, 1)) return false;
            int n = source.ReadAtRate(_input.AsSpan(_inputCount * Channels, read * Channels), 1);
            if (n == 0) return false;
            _inputCount += n;
        }
        long first = Math.Max(_inputStart, expected - Search);
        long last = Math.Max(first, Math.Min(total - 1, expected + Search));
        long position = expected;
        if (_hasTail && Math.Abs(_rate - 1) > .0001)
        {
            double best = Score(expected, expected);
            for (long p = first; p <= last; p += 8)
            {
                double score = Score(p, expected);
                if (score > best) { best = score; position = p; }
            }
            long refineFirst = Math.Max(first, position - 7), refineLast = Math.Min(last, position + 7);
            for (long p = refineFirst; p <= refineLast; p++)
            {
                double score = Score(p, expected);
                if (score > best) { best = score; position = p; }
            }
        }
        // One percent of native rate per second. Fixed slope in output time
        // avoids a jump even where the target changes between tracks.
        double step = .01 * Hop / Rate;
        _rate += Math.Clamp(goal - _rate, -step, step);
        int frames = (int)Math.Min(Hop, Math.Ceiling((total - _generated) / _rate));
        if (frames <= 0) return true;
        for (int i = 0; i < frames; i++)
        {
            float weight = _hasTail ? (float)i / (Hop - 1) : 1;
            for (int c = 0; c < Channels; c++)
            {
                float value = Sample(position + i, c);
                _output[(_pending + i) * Channels + c] = _tail[i * Channels + c] * (1 - weight) + value * weight;
            }
            _generated = Math.Min(total, _generated + _rate);
            _positions[_pending + i] = _generated;
            _rates[_pending + i] = _rate;
        }
        for (int i = 0; i < Hop; i++)
            for (int c = 0; c < Channels; c++)
                _tail[i * Channels + c] = Sample(position + Hop + i, c);
        _hasTail = true;
        _pending += frames;
        return true;
    }

    private float Sample(long frame, int channel)
    {
        long i = frame - _inputStart;
        return (ulong)i < (ulong)_inputCount ? _input[(int)i * Channels + channel] : 0;
    }

    private double Score(long candidate, long expected)
    {
        double dot = 0, norm = 0, reference = 0;
        for (int i = 0; i < Hop; i += 8)
        {
            for (int c = 0; c < Channels; c++)
            {
                double a = _tail[i * Channels + c], b = Sample(candidate + i, c);
                dot += a * b;
                norm += b * b;
                reference += a * a;
            }
        }
        if (norm < 1e-8 || reference < 1e-8) return -Math.Abs(candidate - expected) / (double)Search;
        return dot / Math.Sqrt(norm * reference) - .025 * Math.Abs(candidate - expected) / Search;
    }
}
