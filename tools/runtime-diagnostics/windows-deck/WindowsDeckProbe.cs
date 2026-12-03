using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Microsoft.UI.Xaml.Media;

namespace Laveyana.LavPulse.WinUI;

// Copied into the fixture executable by windows_deck_experiment.py only.
internal static class WindowsDeckProbe
{
    // The historical pre-#220 control exposes the same internal track
    // property, but has no DisplayedTrackChanged event. Poll the real bound
    // model consistently for every variant rather than patching production UI.
    private static readonly PropertyInfo DisplayedTrackProperty = typeof(DeckView).GetProperty(
        "DisplayedTrack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("The deck probe requires the DisplayedTrack property.");

    private static bool IsBound(DeckView deck, CachedTrack track) =>
        ReferenceEquals(DisplayedTrackProperty.GetValue(deck), track);

    private static readonly string? ResultPath = Environment.GetEnvironmentVariable("LAVPULSE_DECK_PROBE_RESULT");
    internal static bool Enabled => !string.IsNullOrEmpty(ResultPath);

    internal static Window CreateWindow()
    {
        int turns = int.Parse(Environment.GetEnvironmentVariable("LAVPULSE_DECK_PROBE_TURNS") ?? "100");
        int fps = int.Parse(Environment.GetEnvironmentVariable("LAVPULSE_DECK_PROBE_FPS") ?? "60");
        var view = new PlayerView();
        view.ApplyAppearance(new PlayerSettings
        {
            WaveformOverview = true,
            WaveformOverviewBeatGrid = true,
            DetailedWaveform = DeckWaveformMode.BeatGrid,
            SpectrumFrameRate = (SpectrumFrameRate)fps
        });
        view.Loaded += RunOnce;
        return new Window(new ContentPage { Content = view })
        {
            Title = "LavPulse deck experiment",
            Width = 900,
            Height = 720
        };

        async void RunOnce(object? sender, EventArgs args)
        {
            view.Loaded -= RunOnce;
            try { await RunAsync(view, turns, fps); }
            catch (Exception ex)
            {
                await SaveAsync(new { stage = "probe_error", error = ex.ToString() });
                throw;
            }
            Microsoft.UI.Xaml.Application.Current.Exit();
        }
    }

    private static async Task RunAsync(PlayerView view, int turns, int fps)
    {
        var a = MakeTrack("Synthetic A", 193);
        var b = MakeTrack("Synthetic B", 751);
        var current = new PlayingTrack(a, PlaybackFormat.SampleRate, Deck.A);
        var spectrum = new FixtureSpectrum();
        var timings = new List<double>(checked(turns * 200));
        double previousFrame = 0;
        bool measuring = false;
        int nativeFrames = 0, layoutSignals = 0;
        var root = (Microsoft.UI.Xaml.FrameworkElement)view.Handler!.PlatformView!;
        root.LayoutUpdated += Layout;
        CompositionTarget.Rendering += Render;
        try
        {
            view.ResumeAnimations(new QueueSnapshot(current, null), true, showOverview: true);
            view.StartPlaybackVisuals(() => spectrum);
            await SaveAsync(new { stage = "waiting_for_first_frame" });
            await WaitForAsync(() => nativeFrames >= 3 && Visible(view.CurrentDeck), "first visible deck");
            for (int i = 0; i <= turns; i++)
            {
                var next = current.Deck == Deck.A
                    ? new PlayingTrack(b, PlaybackFormat.SampleRate / 5, Deck.B)
                    : new PlayingTrack(a, PlaybackFormat.SampleRate / 3, Deck.A);
                await SaveAsync(new { stage = "before_incoming", warmup = i == 0, completed = Math.Max(0, i - 1), requested = turns });
                previousFrame = 0;
                measuring = i > 0;
                view.PrepareNextCover(next.Track);
                var entering = view.IncomingDeck;
                view.ShowDecks(new QueueSnapshot(current, next), false, showOverview: false);
                await view.BeginMixAsync(next.Track, null);
                await WaitForAsync(() => IsBound(entering, next.Track) && Visible(entering) && entering.Opacity >= .99,
                    "incoming deck to bind, show and finish fading");
                view.ShowDecks(new QueueSnapshot(next, null), true, showOverview: false);
                await view.FinishMixAsync(next.Track, static () => { }).WaitAsync(TimeSpan.FromSeconds(8));
                view.ShowDecks(new QueueSnapshot(next, null), true, showOverview: true);
                await WaitForAsync(() => ReferenceEquals(view.CurrentDeck, entering) && Visible(entering) && !view.IncomingDeck.IsVisible,
                    "two decks to settle back to one");
                // Allow the overview to reopen before the next observed collapse.
                await Task.Delay(350);
                measuring = false;
                current = next;
            }
        }
        finally
        {
            CompositionTarget.Rendering -= Render;
            root.LayoutUpdated -= Layout;
            view.StopPlaybackVisuals();
        }

        if (timings.Count == 0) throw new InvalidOperationException("No native rendering intervals were recorded.");
        timings.Sort();
        double Percentile(double p) => timings[(int)Math.Ceiling(p * timings.Count) - 1];
        await SaveAsync(new
        {
            stage = "completed", completed = turns, fps, nativeFrames, layoutSignals,
            intervals = new { samples = timings.Count, meanMs = timings.Average(), p50Ms = Percentile(.5), p95Ms = Percentile(.95),
                p99Ms = Percentile(.99), p999Ms = Percentile(.999), maxMs = timings[^1] }
        });

        void Render(object? sender, object args)
        {
            if (args is not RenderingEventArgs frame) return;
            nativeFrames++;
            if (!measuring) return;
            double milliseconds = frame.RenderingTime.TotalMilliseconds;
            if (previousFrame > 0 && milliseconds > previousFrame) timings.Add(milliseconds - previousFrame);
            if (milliseconds > previousFrame) previousFrame = milliseconds;
        }

        void Layout(object? sender, object args) { if (measuring) layoutSignals++; }
    }

    private static bool Visible(DeckView deck) => deck.IsVisible && deck.Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement native &&
        native.IsLoaded && native.Visibility == Microsoft.UI.Xaml.Visibility.Visible && native.ActualWidth > 0 && native.ActualHeight > 0;

    private static async Task WaitForAsync(Func<bool> ready, string condition)
    {
        long start = Stopwatch.GetTimestamp();
        while (!ready())
        {
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 8) throw new TimeoutException($"Waiting for {condition}.");
            await Task.Delay(15);
        }
    }

    private static async Task SaveAsync(object result)
    {
        string temporary = ResultPath! + ".tmp";
        await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(result)).ConfigureAwait(false);
        File.Move(temporary, ResultPath!, overwrite: true);
    }

    private static CachedTrack MakeTrack(string name, int count)
    {
        const int framesPerPoint = 1920;
        var points = Enumerable.Range(0, count).Select(i =>
            new WaveformPoint(.1f + .8f * (i % 23) / 22, .2f + .05f * (i % 7), .13f, .09f)).ToArray();
        int frames = framesPerPoint * count;
        var beats = Enumerable.Range(0, frames / 24000).Select(i => i * 24000L).ToArray();
        var waveform = new TrackWaveform(points, frames, framesPerPoint)
        {
            Rhythm = new TrackBeatGrid(120, 0, 1, beats) { BeatFrames = beats }
        };
        return new CachedTrack(name, "", waveform);
    }

    private sealed class FixtureSpectrum : ISpectrumSource
    {
        public bool TryReadSpectrum(Span<float> destination, ref long version)
        {
            for (int i = 0; i < destination.Length; i++) destination[i] = .06f * ((version + i) % 8);
            version++;
            return true;
        }
    }
}
