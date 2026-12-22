using Laveyana.Audio.Playback.Telemetry;
#if LAVEYANA_SHARED_UI
using System.Reflection;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;

internal static partial class Program
{
    private static void CheckWaveformDrawing()
    {
        const long total = 90 * Rate + 23;
        const long anchor = 39 * Rate + 31;
        const int interval = Rate / 12;
        const float x = 14, width = 392;
        RectF bounds = new(10, 5, width + 8, 64);
        long[] beats = [0, anchor - Rate / 3, anchor, anchor + Rate / 5, anchor + Rate * 3 / 5, total - 23];
        long[] onsets = [anchor - Rate / 5, anchor + Rate / 7];
        var waveform = new TrackWaveform(
            Enumerable.Repeat(new WaveformPoint(.9f, .6f, .4f, .2f), (int)(total / interval) + 1).ToArray(),
            total, interval)
        {
            Rhythm = new TrackBeatGrid(120, 0, .9f, onsets) { BeatFrames = beats }
        };
        var track = new CachedTrack("waveform", "", waveform);
        var history = new AudioPresentationHistory<QueueSnapshot>(new QueueSnapshot(new PlayingTrack(track, anchor - Rate / 10, Deck.A), null));
        history.Append(Rate / 10, new QueueSnapshot(new PlayingTrack(track, anchor, Deck.A), null));
        history.Append(Rate / 10, new QueueSnapshot(new PlayingTrack(track, anchor + Rate / 10, Deck.A), null));
        history.ReportOutputPosition(Rate / 5);
        history.SetDelay(Rate / 10);
        long presented = history.Read().Current!.Value.Position;
        Require(presented == anchor, "The waveform test did not use the compensated presentation clock.");

        var detail = new WaveformDrawable { Detailed = true, Waveform = waveform, Mode = DeckWaveformMode.Transients };
        var overview = new WaveformDrawable { Waveform = waveform };
        var cursor = detail.CreateCursor();
        var overviewCursor = overview.CreateCursor();
        var target = DispatchProxy.Create<ICanvas, WaveformTestCanvas>();
        var canvas = (WaveformTestCanvas)(object)target;

        foreach (int seconds in WaveformZoomCases)
        {
            detail.Position = overview.Position = presented;
            detail.DetailWindowSeconds = overview.DetailWindowSeconds = seconds;
            long length = seconds * Rate;
            long start = anchor - length / 2;
            canvas.Reset();
            detail.Draw(target, bounds);
            float ExpectedX(long frame) => x + (float)((frame - start) * (double)width / length);
            var drawnBeats = canvas.Lines.Where(line => line.Y0 == bounds.Top + 3 && line.Y1 == bounds.Bottom - 3);
            var drawnOnsets = canvas.Lines.Where(line => line.Y0 == bounds.Top + 1 && line.Y1 == bounds.Top + 7);
            Require(drawnBeats.Select(line => line.X).SequenceEqual(beats.Where(b => b >= start && b <= start + length).Select(ExpectedX)) &&
                drawnOnsets.Select(line => line.X).SequenceEqual(onsets.Where(b => b >= start && b <= start + length).Select(ExpectedX)),
                $"BeatGrid or transient timestamps were incorrectly scaled at {seconds} seconds.");
            var paths = canvas.Paths.ToArray();
            Require(paths is { Length: 3 } && paths[0].Count > 0, "The legacy waveform did not draw.");
            canvas.Reset();
            cursor.Draw(target, bounds);
            Require(canvas.Lines is [{ X: x + width / 2 }],
                $"The {seconds}-second cursor did not follow the compensated presentation frame.");
            canvas.Reset();
            overviewCursor.Draw(target, bounds);
            Require(canvas.Highlight is { } highlight &&
                Math.Abs(highlight.X - (x + (double)width * start / total)) < .001 &&
                Math.Abs(highlight.Width - ((double)width * length / total)) < .001,
                "The overview did not highlight the active detail window.");

            detail.Position++;
            canvas.Reset();
            detail.Draw(target, bounds);
            Require(canvas.Paths.Count == paths.Length &&
                canvas.Paths.Zip(paths).All(pair => ReferenceEquals(pair.First, pair.Second)),
                "Frame-by-frame movement rebuilt the cached waveform geometry.");

            detail.Position = 0;
            canvas.Reset();
            cursor.Draw(target, bounds);
            Require(detail.WindowStart() == 0 && canvas.Lines is [{ X: x }], "The cursor missed the beginning of the track.");
            detail.Position = total;
            canvas.Reset();
            cursor.Draw(target, bounds);
            Require(detail.WindowStart() == total - length && canvas.Lines is [{ X: x + width }],
                "The cursor missed the end of the track.");
        }

        foreach (int fps in new[] { 60, 120 })
        {
            var playhead = new DeckPlayhead();
            playhead.Observe(presented, 1, 0, snap: true);
            for (int frame = 1; frame <= fps / 20; frame++)
                Require(playhead.Advance(frame / (double)fps, total) == presented + frame * Rate / fps,
                    $"The {fps} FPS playhead advanced by an incorrect number of audio frames.");
            playhead.Observe(7, 1, .06, snap: true);
            Require(playhead.Advance(.06, total) == 7, "A seek backward left the waveform at its old position.");
        }
        Console.WriteLine("OK: 1/2/5/15/60-second drawing, beat/transient/overview alignment, edges, and compensated 60/120 FPS playheads.");
    }

    private static void CheckFineWaveformDrawing(TrackWaveform waveform, WaveformDetailCache cache)
    {
        var drawable = new WaveformDrawable { Detailed = true, Waveform = waveform, DetailWindowSeconds = 1 };
        var target = DispatchProxy.Create<ICanvas, WaveformTestCanvas>();
        var canvas = (WaveformTestCanvas)(object)target;
        RectF bounds = new(0, 0, 400, 64);
        drawable.Draw(target, bounds);
        int coarsePoints = canvas.Paths[0].Count;
        canvas.Reset();
        drawable.DetailCache = cache;
        drawable.Draw(target, bounds);
        Require(canvas.Paths[0].Count > 0 && canvas.Paths[0].Count < coarsePoints / 4,
            "The renderer did not use the finer PCM envelope in the same viewport.");
    }
}

public class WaveformTestCanvas : DispatchProxy
{
    public List<(float X, float Y0, float Y1)> Lines { get; } = [];
    public List<PathF> Paths { get; } = [];
    public RectF? Highlight { get; private set; }

    public void Reset()
    {
        Lines.Clear();
        Paths.Clear();
        Highlight = null;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(ICanvas.DrawLine):
                Lines.Add(((float)args![0]!, (float)args[1]!, (float)args[3]!));
                break;
            case nameof(ICanvas.DrawPath):
                Paths.Add((PathF)args![0]!);
                break;
            case nameof(ICanvas.FillRectangle):
                Highlight = new((float)args![0]!, (float)args[1]!, (float)args[2]!, (float)args[3]!);
                break;
            case nameof(ICanvas.RestoreState):
                return true;
        }
        return null;
    }
}
#endif
