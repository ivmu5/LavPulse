namespace Laveyana.Audio;

/// <summary>Canonical stereo PCM format shared by audio analysis, caching and playback.</summary>
public static class CanonicalPcmFormat
{
    public const int SampleRate = 48_000;
    public const int Channels = PcmMixer.ChannelCount;
    public const int Pcm16FrameBytes = Channels * sizeof(short);
    public const int BlockFrames = 1024;
}
