using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

internal sealed class WaveformDrawable : IDrawable
{
    private PlayerColors _colors = MixerTheme.Default.Visualization;
    private Color _overviewHighlight = MixerTheme.Default.Visualization.Accent.WithAlpha(.16f);
    private Color _detailGridColor = MixerTheme.Default.Visualization.Accent.WithAlpha(.72f);
    private Color _overviewGridColor = MixerTheme.Default.Visualization.Accent.WithAlpha(.58f);
    private Color _onsetColor = MixerTheme.Default.Visualization.Alternate.WithAlpha(.94f);
    private static readonly Color ManualBeatColor = Microsoft.Maui.Graphics.Colors.Orange.WithAlpha(.95f);
    private static readonly Color MixDark = Color.FromArgb("#4FE2A2");
    private static readonly Color MixLight = Color.FromArgb("#087A50");
    private static readonly Color MixDarkFill = MixDark.WithAlpha(.15f);
    private static readonly Color MixLightFill = MixLight.WithAlpha(.15f);

    public PlayerColors Colors
    {
        get => _colors;
        set
        {
            _colors = value;
            _overviewHighlight = value.Accent.WithAlpha(.16f);
            _detailGridColor = value.Accent.WithAlpha(.72f);
            _overviewGridColor = value.Accent.WithAlpha(.58f);
            _onsetColor = value.Alternate.WithAlpha(.94f);
        }
    }
    internal MixerTheme Theme { get; set; } = MixerTheme.Default;
    private DeckWaveformMode _mode;
    public DeckWaveformMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            ReleaseBands();
        }
    }
    public bool UseProgressBar { get; set; }

    public TrackWaveform? Waveform
    {
        get => _waveform;
        set
        {
            if (ReferenceEquals(_waveform, value)) return;
            _waveform = value;
#if WINDOWS
            _traceFirstWave = _traceFirstCursor = value is not null;
#endif
            _downbeats = null;
            _dynamics = null;
            ReleaseBands();
        }
    }
    private TrackWaveform? _waveform;
#if WINDOWS
    private bool _traceFirstWave, _traceFirstCursor;
#endif
    private long[]? _downbeats;
    private WaveformDynamics? _dynamics;
    public bool Detailed { get; init; }
    public int DetailWindowSeconds { get; set; } = PlayerSettings.DefaultWaveformDetailSeconds;
    internal WaveformDetailCache? DetailCache { get; set; }
    public long Position { get; set; }
    public long? Preview { get; set; }
    /// <summary>Manual human bass taps, not machine-generated beat-grid anchors.</summary>
    public long[] ManualBeatFrames { get; set; } = [];
    public TrackBeatGrid? AdaptiveRhythm { get; set; }
    internal IntelligentAutoMixPreview? MixPreview { get; set; }

    private RectF _cachedBounds;
    private long _cachedStart;
    private long _cachedLength;
    private long _cachedDetailStart = -1;
    private PathF[]? _bands;
    private readonly PathF _cursorTip = CreateCursorTip();

    public IDrawable CreateCursor() => new Playhead(this);

    /// <summary>Centers the playhead in the cached detail wave, using a frame-accurate offset.</summary>
    public long WindowStart() => Detailed && Waveform is { TotalFrames: > 0 } waveform
        ? DetailWindow(waveform).Start : 0;

    private WaveformViewport DetailWindow(TrackWaveform waveform) =>
        WaveformViewport.Centered(Preview ?? Position, waveform.TotalFrames,
            (long)DetailWindowSeconds * PlaybackFormat.SampleRate);

    private float HorizontalInset => UseProgressBar ? 6 : 4;

    internal double OverviewPosition(double x, double width)
    {
        if (Waveform is not { TotalFrames: > 0 } waveform) return 0;
        double fraction = Math.Clamp((x - HorizontalInset) / Math.Max(1, width - 2 * HorizontalInset), 0, 1);
        return fraction * waveform.TotalFrames;
    }

    internal bool OverviewCursorMoved(long paintedPosition, double width) =>
        Waveform is { TotalFrames: > 0 } waveform &&
        Math.Abs(Position - paintedPosition) * Math.Max(0, width - 2 * HorizontalInset)
            >= .5 * waveform.TotalFrames;

    private static int Columns(float width) => Math.Max(1, (int)(width / 1.65f));

    /// <summary>Draws cached three-band geometry, independently of the playhead overlay.</summary>
    public void Draw(ICanvas canvas, RectF bounds)
    {
        if (!ValidBounds(bounds)) return;
#if WINDOWS
        if (_traceFirstWave && Waveform is { } waveform && bounds.Width > 12 && bounds.Height >= 12)
        {
            _traceFirstWave = false;
            if (PlaybackUiDiagnostics.IsTracingEnabled || PlaybackUiDiagnostics.HasCaptureSubscribers)
            {
                PlaybackUiDiagnostics.Record("Waveform", $"first draw begin detailed={Detailed} frames={waveform.TotalFrames} points={waveform.Points.Count} framesPerPoint={waveform.FramesPerPoint}");
                try { DrawCore(canvas, bounds); }
                catch (Exception ex) { PlaybackUiDiagnostics.RecordFailure("waveform.draw", ex); throw; }
                PlaybackUiDiagnostics.Record("Waveform", $"first draw end detailed={Detailed}");
                return;
            }
        }
#endif
        DrawCore(canvas, bounds);
    }

    private static bool ValidBounds(RectF bounds) =>
        float.IsFinite(bounds.X) && float.IsFinite(bounds.Y) &&
        float.IsFinite(bounds.Width) && float.IsFinite(bounds.Height) &&
        bounds.Width > 0 && bounds.Height > 0;

    private void DrawCore(ICanvas canvas, RectF bounds)
    {
#if ANDROID && LAVPULSE_PERF_TRACE
        using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Waveform.Draw");
#endif
        if (UseProgressBar)
        {
            if (bounds.Width > 12 && bounds.Height >= 12)
            {
                canvas.FillColor = Theme[MixerColor.Border];
                canvas.FillRoundedRectangle(bounds.Left + HorizontalInset, bounds.Center.Y - 3, bounds.Width - 2 * HorizontalInset, 6, 3);
                if (Waveform is { TotalFrames: > 0 } overview)
                {
                    var progressViewport = new WaveformViewport(0, overview.TotalFrames);
                    DrawMixPreview(canvas, bounds, progressViewport, bounds.X + HorizontalInset,
                        bounds.Width - 2 * HorizontalInset);
                    DrawManualBeatMarks(canvas, bounds, progressViewport,
                        bounds.X + HorizontalInset, bounds.Width - 2 * HorizontalInset);
                }
            }
            return;
        }

        canvas.FillColor = Theme[MixerColor.Surface];
        canvas.FillRoundedRectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height, 6);
        if (bounds.Width < 8 || bounds.Height < 8) return;

        float x = bounds.X + HorizontalInset;
        float width = bounds.Width - 2 * HorizontalInset;
        float middle = bounds.Center.Y;
        canvas.StrokeColor = Theme[MixerColor.Border];
        canvas.StrokeSize = 1;
        canvas.DrawLine(x, middle, x + width, middle);

        if (Waveform is not { TotalFrames: > 0, FramesPerPoint: > 0 } waveform || waveform.Points.Count == 0) return;

        var viewport = Detailed ? DetailWindow(waveform) : new WaveformViewport(0, waveform.TotalFrames);
        if (viewport.Length <= 0 || width <= 0) return;
        int columns = Columns(width);
        float spacing = width / columns;
        long meshStart = viewport.Start / viewport.Length * viewport.Length;
        var detail = Detailed ? DetailCache?.GetPage(viewport, meshStart, allowRead: Preview is null) : null;
        long detailStart = detail?.StartFrame ?? -1;
        if (_cachedBounds != bounds || _cachedStart != meshStart || _cachedLength != viewport.Length ||
            _cachedDetailStart != detailStart || _bands is null)
        {
            ReleaseBands();
            // Two adjacent detail windows cover the viewport until the playhead crosses the next chunk.
            int meshWindows = Detailed ? 2 : 1;
            _dynamics ??= new WaveformDynamics(waveform.Points);
            _bands = BuildBands(waveform, _dynamics, detail, meshStart, viewport.Length * meshWindows, columns * meshWindows,
                x, spacing, middle, bounds.Height / 2 - 4);
            _cachedBounds = bounds;
            _cachedStart = meshStart;
            _cachedLength = viewport.Length;
            _cachedDetailStart = detailStart;
        }
        canvas.SaveState();
        canvas.ClipRectangle(x, bounds.Top, width, bounds.Height);
        canvas.Translate(viewport.XAt(meshStart, 0, width), 0);
        canvas.StrokeSize = Math.Clamp(spacing * 0.78f, 1, 2);
        canvas.StrokeColor = Colors.WaveLow;
        canvas.DrawPath(_bands[0]);
        canvas.StrokeColor = Colors.WaveMid;
        canvas.DrawPath(_bands[1]);
        canvas.StrokeColor = Colors.Alternate;
        canvas.DrawPath(_bands[2]);
        canvas.RestoreState();

        // Overlay the grid and accents after the colored waveform: previously the bars
        // obscured the faint grid and made valid beat positions nearly invisible.
        if ((Mode != DeckWaveformMode.Color || AdaptiveRhythm is not null) &&
            (AdaptiveRhythm ?? waveform.Rhythm) is { HasBeatGrid: true } rhythm)
        {
            DrawBeatGrid(canvas, bounds, rhythm, viewport, x, width);
            if (Detailed && AdaptiveRhythm is null) DrawDownbeats(canvas, bounds, viewport, x, width);
        }
        if (Mode == DeckWaveformMode.Transients && Detailed && waveform.Rhythm is { } transients)
            DrawOnsetMarks(canvas, bounds, transients.TransientFrames, viewport, x, width);
        DrawMixPreview(canvas, bounds, viewport, x, width);
        DrawManualBeatMarks(canvas, bounds, viewport, x, width);
    }

    private void DrawMixPreview(ICanvas canvas, RectF bounds, WaveformViewport viewport, float x, float width)
    {
        if (MixPreview is not { } mix || Waveform is not { } waveform ||
            !ReferenceEquals(mix.Outgoing.Waveform, waveform) || viewport.Length <= 0 || width <= 0 ||
            mix.EndFrame < viewport.Start || mix.CandidateStartFrames.Count == 0 ||
            mix.CandidateStartFrames[0] > viewport.End)
            return;

        canvas.SaveState();
        canvas.ClipRectangle(x, bounds.Top, width, bounds.Height);
        float left = viewport.XAt(Math.Max(viewport.Start, mix.SelectedStartFrame), x, width);
        float right = viewport.XAt(Math.Min(viewport.End, mix.EndFrame), x, width);
        canvas.FillColor = Theme.IsLight ? MixLightFill : MixDarkFill;
        if (right > left) canvas.FillRectangle(left, bounds.Top + 1, right - left, bounds.Height - 2);
        canvas.StrokeColor = Theme.IsLight ? MixLight : MixDark;
        canvas.StrokeSize = 1;
        var starts = mix.CandidateStartFrames;
        for (int i = 0; i < starts.Count; i++)
        {
            long frame = starts[i];
            if (frame == mix.SelectedStartFrame || frame < viewport.Start || frame > viewport.End) continue;
            float marker = viewport.XAt(frame, x, width);
            // Short split ticks distinguish alternatives from the beat grid and selected start.
            float tick = Math.Min(7, bounds.Height / 4);
            canvas.DrawLine(marker, bounds.Top + 1, marker, bounds.Top + 1 + tick);
            canvas.DrawLine(marker, bounds.Bottom - 1 - tick, marker, bounds.Bottom - 1);
        }
        if (mix.SelectedStartFrame >= viewport.Start && mix.SelectedStartFrame <= viewport.End)
        {
            float marker = viewport.XAt(mix.SelectedStartFrame, x, width);
            canvas.StrokeSize = 2;
            canvas.DrawLine(marker, bounds.Top + 1, marker, bounds.Bottom - 1);
        }
        canvas.RestoreState();
    }

    private void DrawManualBeatMarks(ICanvas canvas, RectF bounds, WaveformViewport viewport,
        float x, float width)
    {
        var beats = ManualBeatFrames;
        if (beats.Length == 0 || viewport.Length <= 0 || width <= 0) return;
        int index = Array.BinarySearch(beats, viewport.Start);
        if (index < 0) index = ~index;
        float lastX = float.NegativeInfinity;
        canvas.SaveState();
        canvas.ClipRectangle(x, bounds.Top, width, bounds.Height);
        canvas.StrokeColor = ManualBeatColor;
        canvas.StrokeSize = 2;
        for (int drawn = 0; index < beats.Length && beats[index] <= viewport.End &&
             drawn < 1000; index++)
        {
            float marker = viewport.XAt(beats[index], x, width);
            if (marker - lastX < (Detailed ? 2 : 3)) continue;
            // Distinct short orange ticks are user presses, never an inferred full grid.
            canvas.DrawLine(marker, bounds.Top + 1, marker,
                bounds.Top + (Detailed ? 12 : 10));
            lastX = marker;
            drawn++;
        }
        canvas.RestoreState();
    }

    /// <summary>Draws real rhythmic ticks, downsampled for a full-track overview to avoid visual noise.</summary>
    private void DrawBeatGrid(ICanvas canvas, RectF bounds, TrackBeatGrid grid, WaveformViewport viewport,
        float x, float width)
    {
        long[] beats = grid.BeatFrames;
        if (beats.Length < 4) return;
        int first = Array.BinarySearch(beats, viewport.Start);
        if (first < 0) first = ~first;
        if (first >= beats.Length) return;
        int stride = 1;
        if (!Detailed)
        {
            double averagePeriod = (beats[^1] - beats[0]) / (double)(beats.Length - 1);
            while (stride < 1024 && averagePeriod * stride * width / viewport.Length < 11) stride *= 2;
            first = (first + stride - 1) / stride * stride;
        }
        canvas.SaveState();
        canvas.ClipRectangle(x, bounds.Top, width, bounds.Height);
        canvas.StrokeColor = Detailed ? _detailGridColor : _overviewGridColor;
        canvas.StrokeSize = Detailed ? 1.2f : 1.5f;
        for (int index = first, drawn = 0;
             index < beats.Length && beats[index] <= viewport.End && drawn < 300;
             index += stride, drawn++)
        {
            // BeatFrames includes local tempo corrections; never reconstruct a constant-period grid.
            float px = viewport.XAt(beats[index], x, width);
            canvas.DrawLine(px, bounds.Top + 3, px, bounds.Bottom - 3);
        }
        canvas.RestoreState();
    }

    private void DrawDownbeats(ICanvas canvas, RectF bounds, WaveformViewport viewport, float x, float width)
    {
        // Only the detailed beat-grid view needs these markers.
        var downbeats = _downbeats ??= Waveform?.MusicProfile?.Meter.Where(m => m.Confidence >= .35f)
            .SelectMany(m => m.Downbeats).Distinct().Order().ToArray() ?? [];
        if (downbeats.Length == 0) return;
        int first = Array.BinarySearch(downbeats, viewport.Start);
        if (first < 0) first = ~first;
        canvas.SaveState();
        canvas.ClipRectangle(x, bounds.Top, width, bounds.Height);
        canvas.StrokeColor = Colors.Accent;
        canvas.StrokeSize = 2.5f;
        for (int i = first; i < downbeats.Length && downbeats[i] <= viewport.End; i++)
        {
            float px = viewport.XAt(downbeats[i], x, width);
            canvas.DrawLine(px, bounds.Top + 3, px, bounds.Bottom - 3);
        }
        canvas.RestoreState();
    }

    private void DrawOnsetMarks(ICanvas canvas, RectF bounds, long[] onsets, WaveformViewport viewport, float x, float width)
    {
        if (onsets.Length == 0) return;
        int first = Array.BinarySearch(onsets, viewport.Start);
        if (first < 0) first = ~first;
        canvas.SaveState();
        canvas.ClipRectangle(x, bounds.Top, width, bounds.Height);
        canvas.StrokeColor = _onsetColor;
        canvas.StrokeSize = 1.5f;
        for (int i = first; i < onsets.Length && onsets[i] <= viewport.End; i++)
        {
            float px = viewport.XAt(onsets[i], x, width);
            canvas.DrawLine(px, bounds.Top + 1, px, bounds.Top + 7);
        }
        canvas.RestoreState();
    }

    private void ReleaseBands()
    {
        if (_bands is null) return;
        foreach (var band in _bands) band.Dispose();
        _bands = null;
    }

    private static PathF[] BuildBands(TrackWaveform waveform, WaveformDynamics dynamics, WaveformDetailPage? detail,
        long start, long length, int columns, float x, float spacing, float middle, float scale)
    {
        PathF[] bands = [new(), new(), new()];
        IReadOnlyList<WaveformPoint> points = detail?.Points ?? waveform.Points;
        long origin = detail?.StartFrame ?? 0;
        int interval = detail is null ? waveform.FramesPerPoint : WaveformDetailPage.FramesPerPoint;
        for (int column = 0; column < columns; column++)
        {
            long fromFrame = start + length * column / columns;
            if (fromFrame >= waveform.TotalFrames) break;
            long columnEnd = start + length * (column + 1) / columns;
            long toFrame = Math.Min(waveform.TotalFrames, columnEnd);
            long firstPoint = (fromFrame - origin) / interval;
            if (firstPoint < 0 || firstPoint >= points.Count) break;
            int from = (int)firstPoint;
            long lastFrame = Math.Max(fromFrame, toFrame - 1);
            int to = (int)Math.Min(points.Count - 1L, (lastFrame - origin) / interval);
            WaveformPoint point = points[from];
            for (int index = from + 1; index <= to; index++) point = point.Combine(points[index]);

            // Both levels use the same track-wide reference so a finer page cannot
            // change the amplitude scale or the bass emphasis as it scrolls into view.
            int firstCoarse = detail is null ? from :
                (int)Math.Min(waveform.Points.Count - 1L, fromFrame / waveform.FramesPerPoint);
            int lastCoarse = detail is null ? to :
                (int)Math.Min(waveform.Points.Count - 1L, lastFrame / waveform.FramesPerPoint);
            float bassAttack = dynamics.BassAttack(firstCoarse);
            for (int index = firstCoarse + 1; index <= lastCoarse; index++)
                bassAttack = Math.Max(bassAttack, dynamics.BassAttack(index));

            // Preserve the differences between quiet material and real transients. The former
            // sqrt(Peak) curve raised weak intervals so much that drum hits looked almost flat.
            float sum = point.Low * 1.35f + point.Mid + point.High * .8f;
            if (!float.IsFinite(sum) || !float.IsFinite(point.Peak) || point.Peak < 0.001f || sum <= 0) continue;

            float height = dynamics.Height(point.Peak, bassAttack) * scale;
            if (!float.IsFinite(height) || height <= 0) continue;
            float low = height * (point.Low * 1.35f / sum);
            float mid = height * (point.Mid / sum);
            float fraction = toFrame < columnEnd ? (float)(toFrame - fromFrame) / (columnEnd - fromFrame) : 1;
            float bar = x + spacing * (column + 0.5f * fraction);
            AddBand(bands[0], bar, middle, 0, low);
            AddBand(bands[1], bar, middle, low, low + mid);
            AddBand(bands[2], bar, middle, low + mid, height);
        }
        return bands;
    }

    private static void AddBand(PathF path, float x, float middle, float start, float end)
    {
        if (!float.IsFinite(x) || !float.IsFinite(middle) || !float.IsFinite(start) || !float.IsFinite(end) || end <= start) return;
        path.MoveTo(x, middle - end);
        path.LineTo(x, middle - start);
        path.MoveTo(x, middle + start);
        path.LineTo(x, middle + end);
    }

    private void DrawCursor(ICanvas canvas, RectF bounds)
    {
        if (Waveform is not { TotalFrames: > 0 } waveform || bounds.Width <= 12 || bounds.Height < 12) return;

        if (UseProgressBar)
        {
            DrawProgress(canvas, bounds, waveform.TotalFrames);
            return;
        }

        if (waveform.Points.Count == 0) return;
        float x = bounds.Left + HorizontalInset;
        float width = bounds.Width - 2 * HorizontalInset;
        var detail = DetailWindow(waveform);
        var viewport = Detailed ? detail : new WaveformViewport(0, waveform.TotalFrames);
        if (!Detailed)
        {
            float left = viewport.XAt(detail.Start, x, width);
            canvas.FillColor = _overviewHighlight;
            canvas.FillRectangle(left, bounds.Y + 4, viewport.XAt(detail.End, x, width) - left, bounds.Height - 8);
        }

        if (Preview is long preview)
        {
            float marker = viewport.XAt(preview, x, width);
            canvas.FillColor = Theme[MixerColor.Preview];
            for (float y = bounds.Y + 3; y < bounds.Bottom - 5; y += 7)
            {
                canvas.FillRectangle(marker - 1, y, 2, 4);
            }
        }

        if (Position >= viewport.Start && Position <= viewport.End)
        {
            float marker = viewport.XAt(Position, x, width);
            canvas.StrokeColor = Theme[MixerColor.Text];
            canvas.StrokeSize = 2;
            canvas.DrawLine(marker, bounds.Y + 3, marker, bounds.Bottom - 3);
            canvas.FillColor = Theme[MixerColor.Text];
            canvas.SaveState();
            canvas.Translate(marker, bounds.Y + 3);
            canvas.FillPath(_cursorTip);
            canvas.RestoreState();
        }
    }

    private static PathF CreateCursorTip()
    {
        var triangle = new PathF();
        triangle.MoveTo(-4, 0);
        triangle.LineTo(4, 0);
        triangle.LineTo(0, 7);
        triangle.Close();
        return triangle;
    }

    private void DrawProgress(ICanvas canvas, RectF bounds, long frames)
    {
        float start = bounds.Left + HorizontalInset;
        float width = bounds.Width - 2 * HorizontalInset;
        float played = width * Math.Clamp((float)Position / frames, 0, 1);
        if (played > 0)
        {
            canvas.FillColor = Colors.Accent;
            canvas.FillRoundedRectangle(start, bounds.Center.Y - 3, played, 6, Math.Min(3, played / 2));
        }

        canvas.FillColor = Theme[MixerColor.Text];
        canvas.FillCircle(start + played, bounds.Center.Y, 4);
        if (Preview is long frame)
        {
            canvas.FillColor = Theme[MixerColor.Preview];
            canvas.FillCircle(start + width * Math.Clamp((float)frame / frames, 0, 1), bounds.Center.Y, 5);
        }
    }

    private sealed class Playhead(WaveformDrawable waveform) : IDrawable
    {
        public void Draw(ICanvas canvas, RectF bounds)
        {
            if (!ValidBounds(bounds)) return;
#if WINDOWS
            if (waveform._traceFirstCursor && waveform.Waveform is not null && bounds.Width > 12 && bounds.Height >= 12)
            {
                waveform._traceFirstCursor = false;
                if (PlaybackUiDiagnostics.IsTracingEnabled || PlaybackUiDiagnostics.HasCaptureSubscribers)
                {
                    PlaybackUiDiagnostics.Record("Waveform", $"first cursor begin detailed={waveform.Detailed}");
                    try { waveform.DrawCursor(canvas, bounds); }
                    catch (Exception ex) { PlaybackUiDiagnostics.RecordFailure("waveform.draw", ex); throw; }
                    PlaybackUiDiagnostics.Record("Waveform", $"first cursor end detailed={waveform.Detailed}");
                    return;
                }
            }
#endif
            waveform.DrawCursor(canvas, bounds);
        }
    }
}
