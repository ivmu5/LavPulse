using System.Runtime.InteropServices;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Caching;

/// <summary>Records the same samples supplied to the downstream analysis.</summary>
internal sealed class RecordingPcmSource(IPcmSource source, Stream output) : IPcmSource
{
    private short[] _buffer = [];

    public int SampleRate => source.SampleRate;

    public int Read(Span<float> destination)
    {
        const int channels = CanonicalPcmFormat.Channels;
        if (destination.Length % channels != 0)
            throw new ArgumentException("Cache recording requires complete stereo frames.", nameof(destination));
        if (destination.IsEmpty) return 0;

        int frames = source.Read(destination);
        if ((uint)frames > (uint)(destination.Length / channels))
            throw new InvalidDataException("The PCM source returned an invalid frame count.");
        if (frames == 0) return 0;
        int samples = frames * channels;
        if (_buffer.Length < samples)
            _buffer = new short[samples];

        var pcm = _buffer.AsSpan(0, samples);
        Pcm16.Encode(destination[..samples], pcm);
        output.Write(MemoryMarshal.AsBytes(pcm));
        return frames;
    }
}
