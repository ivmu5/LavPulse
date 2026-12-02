using Laveyana.Audio.Playback;
using System.Diagnostics;
using System.Threading;

namespace Laveyana.LavPulse.Controls;

public sealed partial class MasterSpectrumView : ContentView
{
    private readonly SpectrumDrawable _drawable = new();
    private readonly float[] _levels = new float[PlaybackFormat.SpectrumBars];
    private readonly GraphicsView _graphics;
    private long _version;
    private ISpectrumSource? _lastSource;
    private SpectrumFrameClock _frameClock;
    private int _framesPerSecond;
    private Func<ISpectrumSource?>? _getSource;
    private Action<double>? _drawUi;
    private VisualElement? _uiFrameTarget;
    private bool _frameLoopRunning;
    private bool _unloaded;
    private volatile bool _measureFrames;
    private UiFrameHistogram? _callbackTiming, _updateTiming;
    private double? _lastMeasuredCallback;
    private long _ticks, _updates, _invalidations, _drawCount, _drawTicks, _maxDrawTicks;
    internal void StartMeasurement()
    {
        _ticks = _updates = _invalidations = 0;
        _drawCount = _drawTicks = _maxDrawTicks = 0;
        _callbackTiming = new();
        _updateTiming = new();
        _lastMeasuredCallback = null;
        _measureFrames = true;
    }
    internal void StopMeasurement() => _measureFrames = false;
    internal (long Ticks, long Updates, long Invalidations) Measurement =>
        (Volatile.Read(ref _ticks), Volatile.Read(ref _updates), Volatile.Read(ref _invalidations));
    internal (long Calls, long Ticks, long MaxTicks) DrawMeasurement =>
        (Volatile.Read(ref _drawCount), Volatile.Read(ref _drawTicks), Volatile.Read(ref _maxDrawTicks));
    internal (UiFrameTiming Callbacks, UiFrameTiming Updates) TimingMeasurement =>
        (_callbackTiming?.Snapshot() ?? default, _updateTiming?.Snapshot() ?? default);
    private bool IsSpectrumActive => _getSource is not null && IsVisible;

    public MasterSpectrumView()
    {
        InputTransparent = true;
        QueueDrawable = new QueueSpectrum(_drawable);
        _graphics = new PlaybackGraphicsView { Drawable = new MeasuredSpectrum(this), InputTransparent = true };
        Content = _graphics;
        ObserveNativeGraphicsView();
        Loaded += (_, _) =>
        {
            _unloaded = false;
            SyncFrameLoop();
        };
        Unloaded += (_, _) =>
        {
            _unloaded = true;
            SyncFrameLoop();
        };
    }

    internal IDrawable QueueDrawable { get; }
    internal event Action? VisualizationChanged;

    internal int FramesPerSecond => _framesPerSecond;
    private bool NeedsFrames => !_unloaded && (IsSpectrumActive || _drawUi is not null);

    internal void SetUiCallback(VisualElement target, Action<double>? drawUi)
    {
        _uiFrameTarget = target;
        _drawUi = drawUi;
        SyncFrameLoop();
    }

    internal void RestartDisplayClock()
    {
        // The native source already follows the display after a focus or mode change.
        // Rebase the cadence without disposing a Choreographer/CADisplayLink callback.
        _frameClock = default;
        _lastMeasuredCallback = null;
        SyncFrameLoop();
    }

    internal void SetAppearance(MixerTheme theme, PlayerSettings settings)
    {
        int requested = (int)settings.SpectrumFrameRate;
        bool frameRateChanged = _framesPerSecond != requested;
        if (frameRateChanged)
        {
            _framesPerSecond = requested;
            _frameClock = default;
            _lastMeasuredCallback = null;
        }
        if (!_drawable.SetAppearance(theme.Visualization, settings, theme.IsLight))
        {
            if (frameRateChanged) SyncFrameLoop();
            return;
        }
        IsVisible = settings.ShowSpectrum && settings.SpectrumWidthPercent > 0;
        SyncFrameLoop();
        if (!IsVisible) ResetLevels();
        InvalidateSpectrum();
        VisualizationChanged?.Invoke();
    }

    /// <summary>Subscribes to a display clock and obtains spectrum snapshots during playback.</summary>
    public void Start(Func<ISpectrumSource?> getSource)
    {
        if (_getSource is not null)
        {
            return;
        }

        _getSource = getSource;
        SyncFrameLoop();
    }

    /// <summary>Releases the display clock and clears the visual state.</summary>
    public void Stop()
    {
        if (_getSource is null)
        {
            return;
        }

        _getSource = null;
        SyncFrameLoop();
        ResetLevels();
        InvalidateSpectrum();
        VisualizationChanged?.Invoke();
    }

    private void SyncFrameLoop()
    {
        bool run = NeedsFrames;
        if (run != _frameLoopRunning)
        {
            _frameLoopRunning = run;
            _frameClock = default;
            _lastMeasuredCallback = null;
            if (run) StartFrameLoop();
            else StopFrameLoop();
        }
        ApplyNativeFrameRateHint();
    }

    private void ResetLevels()
    {
        _version = 0;
        _lastSource = null;
        Array.Clear(_levels);
        _drawable.Reset();
    }

    /// <summary>Reads the next audible spectrum and applies elapsed-time smoothing.</summary>
    private void DrawFrame(double time)
    {
        if (!_frameLoopRunning) return;
#if ANDROID && LAVPULSE_PERF_TRACE
        using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Ui.DisplayTick");
#endif
        bool measure = _measureFrames;
        if (measure)
        {
            Interlocked.Increment(ref _ticks);
            if (double.IsFinite(time) && time >= 0)
            {
                if (_lastMeasuredCallback is not double previous) _lastMeasuredCallback = time;
                else if (time > previous)
                {
                    _callbackTiming?.Record((time - previous) * 1000);
                    _lastMeasuredCallback = time;
                }
            }
        }
        if (!_frameClock.TryAdvance(time, _framesPerSecond, out float elapsed)) return;
#if ANDROID && LAVPULSE_PERF_TRACE
        using var update = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Ui.Update");
#endif
        if (!measure)
        {
            RenderUpdate(time, elapsed);
            return;
        }
        Interlocked.Increment(ref _updates);
        long start = Stopwatch.GetTimestamp();
        try { RenderUpdate(time, elapsed); }
        finally { _updateTiming?.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
    }

    private void RenderUpdate(double time, float elapsed)
    {
        _drawUi?.Invoke(time);
        if (!IsVisible) return;
        if (_getSource?.Invoke() is not { } mix)
        {
            if (_lastSource is not null)
            {
                ResetLevels();
                InvalidateSpectrum();
                VisualizationChanged?.Invoke();
            }
            return;
        }

        bool sourceChanged = !ReferenceEquals(_lastSource, mix);
        if (sourceChanged)
        {
            ResetLevels();
            _lastSource = mix;
        }
        mix.TryReadSpectrum(_levels, ref _version);
        bool redraw = _drawable.Advance(_levels, elapsed, out bool barsChanged);
        if (redraw || sourceChanged)
        {
            InvalidateSpectrum();
            if (barsChanged || sourceChanged) VisualizationChanged?.Invoke();
        }
    }

    private void InvalidateSpectrum()
    {
#if ANDROID && LAVPULSE_PERF_TRACE
        using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Spectrum.Invalidate");
#endif
        if (_measureFrames) Interlocked.Increment(ref _invalidations);
        _graphics.Invalidate();
    }

    private sealed class QueueSpectrum(SpectrumDrawable source) : IDrawable
    {
        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
#if ANDROID && LAVPULSE_PERF_TRACE
            using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.QueueSpectrum.Draw");
#endif
            source.DrawQueueBackground(canvas, dirtyRect);
        }
    }

    private sealed class MeasuredSpectrum(MasterSpectrumView owner) : IDrawable
    {
        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            if (!owner._measureFrames)
            {
                owner._drawable.Draw(canvas, dirtyRect);
                return;
            }
            long start = Stopwatch.GetTimestamp();
            try { owner._drawable.Draw(canvas, dirtyRect); }
            finally
            {
                long elapsed = Stopwatch.GetTimestamp() - start;
                Interlocked.Increment(ref owner._drawCount);
                Interlocked.Add(ref owner._drawTicks, elapsed);
                if (elapsed > owner._maxDrawTicks) Volatile.Write(ref owner._maxDrawTicks, elapsed);
            }
        }
    }

    /// <summary>Starts the display clock for the current platform.</summary>
    partial void StartFrameLoop();
    /// <summary>Stops the display clock and releases its callback.</summary>
    partial void StopFrameLoop();
    partial void ObserveNativeGraphicsView();
    partial void ApplyNativeFrameRateHint();

#if !ANDROID && !WINDOWS && !IOS && !MACCATALYST
    private IDispatcherTimer? _displayTimer;

    /// <summary>Starts the display clock for the current platform.</summary>
    partial void StartFrameLoop()
    {
        _displayTimer = Dispatcher.CreateTimer();
        _displayTimer.Interval = TimeSpan.FromSeconds(1.0 / 60);
        _displayTimer.Tick += OnDisplayTimer;
        _displayTimer.Start();
    }

    /// <summary>Stops the display clock and releases its callback.</summary>
    partial void StopFrameLoop()
    {
        if (_displayTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnDisplayTimer;
            _displayTimer = null;
        }
    }

    /// <summary>Supplies a monotonic timestamp for the fallback animation.</summary>
    private void OnDisplayTimer(object? sender, EventArgs args) =>
        DrawFrame((double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency);
#endif
}
