using Laveyana.Audio;
using Laveyana.Audio.Playback;

Require(CanonicalPcmFormat.SampleRate == 48000 && CanonicalPcmFormat.Channels == 2 &&
    CanonicalPcmFormat.Pcm16FrameBytes == 4 && CanonicalPcmFormat.BlockFrames == 1024,
    "The canonical format changed.");
Require(!typeof(PcmMixer).Assembly.GetReferencedAssemblies().Any(a =>
    a.Name?.StartsWith("Laveyana.", StringComparison.Ordinal) == true ||
    a.Name?.StartsWith("Microsoft.Maui", StringComparison.Ordinal) == true),
    "The core depends on a product or another audio module.");

float[] samples = [2, -2, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1, -1, 0, .5f];
var repeated = Enumerable.Range(0, 9).SelectMany(_ => samples).ToArray();
var encoded = new short[repeated.Length];
Pcm16.Encode(repeated, encoded);
short[] expected = [short.MaxValue, short.MinValue, 0, 0, 0, short.MaxValue, short.MinValue, 0, 16384];
Require(encoded.SequenceEqual(Enumerable.Range(0, 9).SelectMany(_ => expected)), "PCM16 conversion changed.");
var decoded = new float[encoded.Length];
Pcm16.Decode(encoded, decoded);
Require(decoded.Zip(encoded).All(pair => pair.First == pair.Second / 32768f), "PCM16 decode changed.");

var left = new PcmInput(new BufferSource([.5f, -.5f, 1, -1]));
var right = new PcmInput(new BufferSource([1, 1]), .5f);
var mixer = new PcmMixer([left, right]);
var output = new float[6];
mixer.Render(output);
Require(output.SequenceEqual(new float[] { 1, 0, 1, -1, 0, 0 }), "Stereo mix or short-read padding changed.");
Require(mixer.Spectrum.Bands.Count == 48, "Default Master spectrum shape changed.");

var silent = new PcmMixer([new PcmInput(new BufferSource([float.NaN, 1]), 0)]);
silent.Render(output);
Require(output.All(v => v == 0), "Muted input generated samples.");
Expect<ArgumentException>(() => mixer.Render(new float[1]));
Expect<InvalidOperationException>(() => new PcmMixer([new PcmInput(new InvalidSource())]).Render(output));
var duplicate = new BufferSource([0, 0]);
Expect<ArgumentException>(() => new PcmMixer([new PcmInput(duplicate), new PcmInput(duplicate)]));

Console.WriteLine("OK: standalone audio core format, PCM16, mixer, padding and source validation.");

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

sealed class BufferSource(float[] samples) : IPcmSource
{
    private int _offset;
    public int SampleRate => CanonicalPcmFormat.SampleRate;
    public int Read(Span<float> destination)
    {
        int count = Math.Min(destination.Length, samples.Length - _offset);
        samples.AsSpan(_offset, count).CopyTo(destination);
        _offset += count;
        return count / CanonicalPcmFormat.Channels;
    }
}

sealed class InvalidSource : IPcmSource
{
    public int SampleRate => CanonicalPcmFormat.SampleRate;
    public int Read(Span<float> destination) => -1;
}
