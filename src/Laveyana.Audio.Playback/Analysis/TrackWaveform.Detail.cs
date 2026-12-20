using Laveyana.Audio.Analysis.Waveform;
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
        var filter = new WaveformBandFilter(PlaybackFormat.SampleRate);
        if (lead > 0)
        {
            var prefix = samples[..(lead * channels)];
            source.ReadExactly(MemoryMarshal.AsBytes(prefix));
            filter.MeasurePcm16(prefix);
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
                points[point++] = filter.MeasurePcm16(block.Slice(offset, Math.Min(interval * channels, count - offset)));
            remaining -= count / channels;
        }
        return new(start, start + length, points);
    }
}
