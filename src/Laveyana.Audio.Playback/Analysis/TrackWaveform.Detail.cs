using System.Numerics;
using System.Runtime.InteropServices;

namespace Laveyana.Audio.Playback;

internal sealed record WaveformDetailPage(long StartFrame, long EndFrame, WaveformPoint[] Points)
{
    internal const int FramesPerPoint = PlaybackFormat.SampleRate / 200;
    internal const int MaximumFrames = 10 * PlaybackFormat.SampleRate;
}

public sealed partial record TrackWaveform
{
    /// <summary>Builds a small display-only envelope from prepared stereo PCM16.</summary>
    internal static WaveformDetailPage ReadDetailPage(CachedTrack track, long start, CancellationToken token)
    {
        const int interval = WaveformDetailPage.FramesPerPoint;
        const int channels = PlaybackFormat.Channels;
        const int warmup = 4 * interval;
        token.ThrowIfCancellationRequested();
        long length = Math.Min(WaveformDetailPage.MaximumFrames, track.Waveform.TotalFrames - start);
        if (start < 0 || length <= 0) throw new ArgumentOutOfRangeException(nameof(start));

        using var source = new FileStream(track.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 1, FileOptions.SequentialScan);
        // The small lead-in lets the recursive band filters settle across page boundaries.
        int lead = (int)Math.Min(start, warmup);
        source.Position = checked((start - lead) * PlaybackFormat.Pcm16FrameBytes);
        Span<short> samples = stackalloc short[8 * interval * channels];
        var left = new BandFilter();
        var right = new BandFilter();
        float bass = FilterCoefficient(PlaybackFormat.SampleRate, 220);
        float treble = FilterCoefficient(PlaybackFormat.SampleRate, 2400);
        if (lead > 0)
        {
            var prefix = samples[..(lead * channels)];
            source.ReadExactly(MemoryMarshal.AsBytes(prefix));
            Measure(prefix);
        }

        var points = new WaveformPoint[(int)((length + interval - 1) / interval)];
        int point = 0;
        long remaining = length;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(remaining * channels, samples.Length);
            var block = samples[..count];
            source.ReadExactly(MemoryMarshal.AsBytes(block));
            for (int offset = 0; offset < count; offset += interval * channels)
                points[point++] = ToPoint(Measure(block.Slice(offset, Math.Min(interval * channels, count - offset))));
            remaining -= count / channels;
        }
        return new(start, start + length, points);

        Vector4 Measure(ReadOnlySpan<short> block)
        {
            Vector4 peak = Vector4.Zero;
            for (int index = 0; index < block.Length; index += channels)
            {
                var leftBands = left.Process(block[index] / 32768f, bass, treble);
                var rightBands = right.Process(block[index + 1] / 32768f, bass, treble);
                peak = Vector4.Max(peak, Vector4.Max(leftBands, rightBands));
            }
            return peak;
        }
    }
}
