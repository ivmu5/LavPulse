namespace Laveyana.Audio.Playback;

public readonly record struct WaveformPoint(float Peak, float Low, float Mid, float High)
{
    /// <summary>Merges the peaks of adjacent analysis intervals.</summary>
    public WaveformPoint Combine(WaveformPoint other) => new(
        Math.Max(Peak, other.Peak), Math.Max(Low, other.Low),
        Math.Max(Mid, other.Mid), Math.Max(High, other.High));
}
