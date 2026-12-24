using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;

internal static partial class Program
{
    private static readonly int[] WaveformZoomCases = [1, 2, 5, 15, 60];

    private static async Task CheckWaveformDetailAsync(string directory)
    {
        const int interval = WaveformDetailPage.FramesPerPoint;
        const long total = 17 * Rate + 3;
        const long firstHit = Rate / 4 + 19;
        const long secondHit = firstHit + 3 * interval;
        const int storedInterval = Rate / 12;
        string path = Path.Combine(directory, "waveform-detail.pcm");
        using (var stream = File.Create(path))
        using (var writer = new BinaryWriter(stream))
        {
            stream.SetLength(total * PlaybackFormat.Pcm16FrameBytes);
            stream.Position = firstHit * PlaybackFormat.Pcm16FrameBytes;
            writer.Write((short)0);
            writer.Write(short.MinValue);
            stream.Position = secondHit * PlaybackFormat.Pcm16FrameBytes;
            writer.Write((short)24576);
            stream.Position = (total - 1) * PlaybackFormat.Pcm16FrameBytes;
            writer.Write((short)16384);
        }

        var original = new TrackWaveform(
            Enumerable.Repeat(new WaveformPoint(1, .6f, .4f, .2f), (int)(total / storedInterval) + 1).ToArray(),
            total, storedInterval);
        var track = new CachedTrack("detail", path, original);
        var fine = WaveformDetailReader.ReadDetailPage(track, 0, CancellationToken.None);
        Require(firstHit / storedInterval == secondHit / storedInterval &&
            fine.Points[firstHit / interval].Peak == 1 && fine.Points[secondHit / interval].Peak == .75f &&
            fine.Points[firstHit / interval + 1].Peak == 0,
            "The fine PCM envelope merged two attacks in a single legacy bucket or missed one channel.");
        Require(fine.Points.Length == 2000 && fine.EndFrame == 10 * Rate,
            "A fine PCM envelope exceeded the page budget.");
        var tail = WaveformDetailReader.ReadDetailPage(track, 16 * Rate, CancellationToken.None);
        Require(tail.EndFrame == total && tail.Points.Length == 201 && tail.Points[^1].Peak == .5f,
            "The detail page dropped a partial final point.");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            WaveformDetailReader.ReadDetailPage(track, 0, cancellation.Token);
            throw new InvalidOperationException("The detail reader ignored cancellation.");
        }
        catch (OperationCanceledException) { }

        using var completed = new SemaphoreSlim(0);
        var cache = new WaveformDetailCache(() => completed.Release());
        var view = new WaveformViewport(0, Rate);
        cache.SetTrack(track);
        Require(cache.GetPage(view, 0) is null && await completed.WaitAsync(TimeSpan.FromSeconds(5)),
            "The cached waveform did not draw as the reserve while fine detail was read.");
        var firstPage = cache.GetPage(view, 0);
        Require(firstPage is { StartFrame: 0 }, "The deck did not receive the page for its track.");
#if LAVEYANA_SHARED_UI
        CheckFineWaveformDrawing(track.Waveform, cache);
#endif

        // Check the cache and viewport calculations at both display cadences within a moving mesh.
        foreach (int fps in new[] { 60, 120 })
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool reused = true;
            for (int i = 0; i < fps; i++)
            {
                var moving = WaveformViewport.Centered(Rate / 2 + i * (Rate / fps), total, Rate);
                reused &= ReferenceEquals(firstPage, cache.GetPage(moving, 0));
            }
            Require(GC.GetAllocatedBytesForCurrentThread() == before && reused,
                $"The cached detail path allocated or changed pages during a {fps} FPS draw sequence.");
        }

        Require(ReferenceEquals(cache.GetPage(new(3 * Rate, Rate), 3 * Rate), firstPage) &&
            await completed.WaitAsync(TimeSpan.FromSeconds(5)), "The cache did not prepare the next page while the old one drew.");
        Require(cache.GetPage(new(4 * Rate, Rate), 4 * Rate) is { StartFrame: 4 * Rate },
            "Fine detail was unavailable at the next page boundary.");
        cache.SetTrack(track: null);
        Require(cache.GetPage(view, 0) is null && ReferenceEquals(track.Waveform, original) &&
            new FileInfo(path).Length == total * PlaybackFormat.Pcm16FrameBytes, "Fine detail modified the track cache.");

        cache.SetTrack(new CachedTrack("missing", path + ".missing", original));
        Require(cache.GetPage(view, 0) is null && await completed.WaitAsync(TimeSpan.FromSeconds(5)) &&
            cache.GetPage(view, 0) is null, "A missing PCM file broke the reserve waveform.");
        cache.SetTrack(track);
        Require(cache.GetPage(view, 0) is null && await completed.WaitAsync(TimeSpan.FromSeconds(5)) &&
            cache.GetPage(view, 0) is { StartFrame: 0 }, "A failed read prevented fine detail on the next track.");
        cache.SetTrack(track: null);

        foreach (int seconds in WaveformZoomCases)
        {
            long length = Math.Min(total, seconds * Rate);
            Require(WaveformViewport.Centered(0, total, seconds * Rate) == new WaveformViewport(0, length) &&
                WaveformViewport.Centered(total, total, seconds * Rate) == new WaveformViewport(total - length, length),
                $"The {seconds}-second detail window lost the beginning or end of the track.");
        }
        Console.WriteLine("OK: PCM-backed waveform detail, bounded pages, fallback, and cached 60/120 FPS viewport calculations.");
    }
}
