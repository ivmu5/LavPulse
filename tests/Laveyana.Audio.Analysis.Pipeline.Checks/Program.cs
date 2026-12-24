using Laveyana.Audio;
using Laveyana.Audio.Playback;

var assembly = typeof(TrackWaveform).Assembly;
Require(assembly.GetName().Name == "Laveyana.Audio.Analysis.Pipeline", "Pipeline did not own the result model.");
string[] forbidden = ["Laveyana.Audio.Playback", "Laveyana.Audio.Decoding", "Laveyana.Audio.Caching",
    "Laveyana.Audio.Storage", "Laveyana.Audio.Analysis.Scheduling", "Laveyana.LavPulse", "NLayer", "NVorbis"];
Require(assembly.GetReferencedAssemblies().All(reference => !forbidden.Contains(reference.Name) &&
    reference.Name?.StartsWith("Microsoft.Maui", StringComparison.Ordinal) != true) &&
    forbidden.All(name => !File.Exists(Path.Combine(AppContext.BaseDirectory, name + ".dll"))),
    "The standalone PCM pipeline depends on a player, codec, storage or UI.");

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
foreach (bool parallel in new[] { false, true })
{
    Expect<ArgumentNullException>(() => TrackWaveform.Analyze(null!, timeout.Token, parallel));
    Expect<ArgumentException>(() => TrackWaveform.Analyze(new TestSource([], 44100), timeout.Token, parallel));
    Expect<InvalidDataException>(() => TrackWaveform.Analyze(new TestSource([]), timeout.Token, parallel));
    Expect<InvalidDataException>(() => TrackWaveform.Analyze(new InvalidCount(-1), timeout.Token, parallel));
    Expect<InvalidDataException>(() => TrackWaveform.Analyze(new InvalidCount(4097), timeout.Token, parallel));
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    var unread = new TestSource([0f, 0f]);
    Expect<OperationCanceledException>(() => TrackWaveform.Analyze(unread, cancelled.Token, parallel));
    Require(unread.Reads == 0, "A cancelled analysis read PCM.");

    // Exercise vector and tail normalization on short, irregular blocks.
    float[] pattern = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, 2f, -2f, .25f, -.75f, 0f];
    float[] malformed = Enumerable.Range(0, 10010).Select(i => pattern[i % pattern.Length]).ToArray();
    float[] normalized = malformed.Select(sample => float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0f).ToArray();
    using var actualSource = new TestSource(malformed);
    using var expectedSource = new TestSource(normalized);
    var actual = TrackWaveform.Analyze(actualSource, timeout.Token, parallel);
    var expected = TrackWaveform.Analyze(expectedSource, timeout.Token, parallel);
    Require(actual.TotalFrames == malformed.Length / 2 && actual.TotalFrames == expected.TotalFrames &&
        actual.FramesPerPoint == expected.FramesPerPoint && actual.Points.SequenceEqual(expected.Points) &&
        actual.MusicalKey == expected.MusicalKey &&
        actual.Rhythm!.BeatFrames.SequenceEqual(expected.Rhythm!.BeatFrames) &&
        actual.MusicProfile!.Energy.SequenceEqual(expected.MusicProfile!.Energy),
        "Malformed PCM changed the normalized evidence.");
    Require(!actualSource.Disposed && !expectedSource.Disposed, "Analysis disposed caller-owned PCM.");
    Require(actual.Timing is not null && actual.DecoderBackend is null,
        "PCM-only analysis lost timing or invented codec information.");
}
await ParallelAnalysisChecks.RunAsync();
Console.WriteLine("OK: independent PCM pipeline, input boundaries, normalization, ownership and result parity.");

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}

sealed class TestSource(float[] pcm, int rate = CanonicalPcmFormat.SampleRate) : IPcmSource, IDisposable
{
    private int _offset;
    public int SampleRate => rate;
    public int Reads { get; private set; }
    public bool Disposed { get; private set; }
    public int Read(Span<float> destination)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Reads++;
        int count = Math.Min(246, Math.Min(destination.Length, pcm.Length - _offset));
        pcm.AsSpan(_offset, count).CopyTo(destination);
        _offset += count;
        return count / 2;
    }
    public void Dispose() => Disposed = true;
}

sealed class InvalidCount(int count) : IPcmSource
{
    public int SampleRate => CanonicalPcmFormat.SampleRate;
    public int Read(Span<float> destination) => count;
}
