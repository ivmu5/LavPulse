namespace Laveyana.LavPulse.Controls;

internal readonly record struct WaveformViewport(long Start, long Length)
{
    public long End => Start + Length;

    public static WaveformViewport Centered(long position, long totalFrames, long length)
    {
        long center = Math.Clamp(position, 0, totalFrames);
        length = Math.Min(length, totalFrames);
        return new(Math.Clamp(center - length / 2, 0, totalFrames - length), length);
    }

    public float XAt(long frame, float x, float width) => x + (float)((frame - Start) * (double)width / Length);
}
