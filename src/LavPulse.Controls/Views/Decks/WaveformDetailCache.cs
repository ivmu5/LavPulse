using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

/// <summary>Retains at most two fine PCM envelopes for the visible detail wave.</summary>
internal sealed class WaveformDetailCache(Action notifyReady)
{
    internal const int MaximumWindowSeconds = 3;
    private const int PageStep = WaveformDetailPage.MaximumFrames - 2 * MaximumWindowSeconds * PlaybackFormat.SampleRate;
    private const int LookAheadFrames = PlaybackFormat.SampleRate;

    private CachedTrack? _track;
    private WaveformDetailPage? _latest, _previous;
    private Task<WaveformDetailPage>? _load;
    private CancellationTokenSource? _cancellation;
    private bool _unavailable;

    // Called on the drawing thread, like GetPage. Cancellation leaves the reader
    // alive until it exits so a rapid change of track cannot queue multiple reads.
    public void SetTrack(CachedTrack? track)
    {
        if (ReferenceEquals(_track, track)) return;
        _cancellation?.Cancel();
        _track = track;
        _latest = _previous = null;
        _unavailable = false;
        AcceptCompletedPage();
    }

    public WaveformDetailPage? GetPage(WaveformViewport viewport, long meshStart, bool allowRead = true)
    {
        if (_track is not { } track) return null;
        AcceptCompletedPage();
        long total = track.Waveform.TotalFrames;
        long meshEnd = meshStart + Math.Min(total - meshStart, 2 * viewport.Length);
        var ready = Covers(_latest, meshStart, meshEnd) ? _latest
            : Covers(_previous, meshStart, meshEnd) ? _previous : null;
        if (!allowRead) return ready;

        long activeStart = meshStart / PageStep * PageStep;
        long nextStart = activeStart + PageStep;
        // Prefetch while the current mesh is still covered. Near EOF the viewport
        // stops following the playhead, so the final page does not trigger a new read.
        if (ready is not null && nextStart <= total - viewport.Length &&
            viewport.Start >= nextStart - LookAheadFrames)
        {
            activeStart = nextStart;
        }
        if (!_unavailable && _load is null && _latest?.StartFrame != activeStart && _previous?.StartFrame != activeStart)
            StartRead(track, activeStart);
        return ready;
    }

    private static bool Covers(WaveformDetailPage? page, long start, long end) =>
        page is not null && page.StartFrame <= start && page.EndFrame >= end;

    private void StartRead(CachedTrack track, long start)
    {
        _cancellation = new();
        var token = _cancellation.Token;
        _load = Task.Run(() => WaveformDetailReader.ReadDetailPage(track, start, token), token);
        _ = _load.ContinueWith(NotifyCompleted, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void NotifyCompleted(Task<WaveformDetailPage> load)
    {
        if (load.IsFaulted) System.Diagnostics.Debug.WriteLine(load.Exception);
        notifyReady();
    }

    private void AcceptCompletedPage()
    {
        if (_load is not { IsCompleted: true } completed) return;
        _load = null;
        var cancellation = _cancellation!;
        _cancellation = null;
        bool obsolete = cancellation.IsCancellationRequested;
        cancellation.Dispose();
        if (obsolete) return;
        if (completed.IsCompletedSuccessfully)
        {
            _previous = _latest;
            _latest = completed.Result;
        }
        else
        {
            _unavailable = true;
        }
    }
}
