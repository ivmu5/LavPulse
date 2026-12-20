namespace Laveyana.Audio.Playback;

/// <summary>Defines the common sample format used by the cache, mixer and output devices.</summary>
public static class PlaybackFormat
{
    public const int SampleRate = Laveyana.Audio.CanonicalPcmFormat.SampleRate;
    public const int Channels = CanonicalPcmFormat.Channels;
    public const int Pcm16FrameBytes = CanonicalPcmFormat.Pcm16FrameBytes;
    public const int BlockFrames = CanonicalPcmFormat.BlockFrames;
    public const int SpectrumBars = 56;
}

/// <summary>Identifies an independently controllable input deck.</summary>
public enum Deck { A, B }
