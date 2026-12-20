using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Decoding;

/// <summary>A streamed, normalized, 48 kHz stereo PCM decoder. Dispose after use.</summary>
public interface IDecodedAudioSource : IPcmSource, IDisposable
{
    int NativeRate { get; }
    int NativeChannels { get; }
}

/// <summary>Managed decoder entry points; no cache, UI or track preparation required.</summary>
public static class AudioDecoder
{
    public static IDecodedAudioSource OpenMp3(Stream source) => new Mp3PcmSource(source);
    public static IDecodedAudioSource OpenWave(Stream source) => new Mp3PcmSource(new WaveSampleDecoder(source));
    public static IDecodedAudioSource OpenVorbis(Stream source) => new Mp3PcmSource(new VorbisSampleDecoder(source));
}
