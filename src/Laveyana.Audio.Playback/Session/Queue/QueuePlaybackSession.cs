using Laveyana.Audio.Playback.Telemetry;
using Laveyana.Audio.Processing.Equalizer;
namespace Laveyana.Audio.Playback;

/// <summary>Keeps the playback queue and deck cursors across repeated starts of the native audio output.</summary>
public sealed class QueuePlaybackSession : IDisposable
{
    public const int DefaultFadeMilliseconds = 300;

    private readonly QueueSource _queue;
    private readonly MasterEqualizerSource _equalizer;
    private readonly object _spectrumSettings = new();
    private bool _spectrumEnabled = true;
    private MixedPlayback? _mix;
    private PlaybackRenderMetrics? _metrics;
    private readonly PlaybackPressureCounter _pressure = new();

    internal void SetComputePressureEnabled(bool enabled) => _pressure.Enabled = enabled;
    internal long ComputeLateBlocks => _pressure.LateBlocks;

    internal void SetRenderMetrics(PlaybackRenderMetrics? metrics) => Volatile.Write(ref _metrics, metrics);
    private const int Idle = 0, Running = 1, Disposed = 2;
    private int _lifecycle;
    private int _visualDelayMilliseconds;

    public QueuePlaybackSession() : this(false) { }

    /// <summary>Creates a queue with the optional experimental background PCM reader.</summary>
    public QueuePlaybackSession(bool experimentalPcmPrefetch)
    {
        _queue = new(experimentalPcmPrefetch);
        _equalizer = new(_queue);
    }

    /// <summary>Cumulative real and substituted output frames in the experimental mode.</summary>
    public PcmPrefetchStatistics PcmPrefetch => _queue.PrefetchStatistics;

    public QueueSnapshot Snapshot => _queue.Snapshot;

    /// <summary>Current advisory overlap and eligible outgoing starts, or null if no aligned automatic start remains.
    /// Real-time source readiness may still require an ordinary fallback.</summary>
    public IntelligentAutoMixPreview? MixPreview => _queue.MixPreview;
    public IntelligentMixStatus MixStatus => _queue.MixStatus;

    /// <summary>Current shared tempo policy and observed deck rate.</summary>
    public MasterTempoStatus MasterTempo => _queue.MasterTempo;

    public void SetMasterTempoEnabled(bool enabled) => _queue.SetMasterTempoEnabled(enabled);

    /// <summary>Closes retired readers on the control thread before evicting PCM files.</summary>
    public void ReleaseRetiredReaders() => _queue.DrainRetired();
    /// <summary>Presentation-time snapshot; use for drawing only, never for audio transport decisions.</summary>
    public QueueSnapshot PresentedSnapshot => Volatile.Read(ref _mix)?.PresentedSnapshot ?? _queue.Snapshot;
    public ISpectrumSource? Spectrum => Volatile.Read(ref _mix);

    /// <summary>Current additional presentation delay, including any in-progress adjustment.</summary>
    public int EffectiveVisualDelayMilliseconds => Volatile.Read(ref _mix)?.EffectiveVisualDelayMilliseconds ??
        Volatile.Read(ref _visualDelayMilliseconds);

    /// <summary>Sets the initial track if the playback queue is empty.</summary>
    public void SetFirst(CachedTrack track) => _queue.SetFirst(track);

    /// <summary>Sets the next prepared track without disturbing the playing deck.</summary>
    public bool SetNext(CachedTrack? track) => _queue.SetNext(track);

    /// <summary>Changes the successor only while the expected track is active and no mix has been requested.</summary>
    public bool SetNext(CachedTrack? track, CachedTrack expectedCurrent) => _queue.SetNext(track, expectedCurrent);

    /// <summary>Starts a transition on the next rendered block.</summary>
    public bool RequestMix() => _queue.RequestMix();
    public PlayingTrack? PreparedDeck => _queue.PreparedDeck;
    public bool SetManualDeckMode(bool enabled) => _queue.SetManualDeckMode(enabled);
    public bool TrySetPreparedRate(CachedTrack track, double rate) => _queue.TrySetPreparedRate(track, rate);
    public bool TrySetManualCurrentRate(CachedTrack track, double rate) => _queue.TrySetManualCurrentRate(track, rate);

    /// <summary>Configures whether to mix into the next track at the end of the current one.</summary>
    public void ConfigureMix(bool automatic, bool intelligent, int milliseconds) =>
        _queue.ConfigureMix(automatic, intelligent, milliseconds);

    public void SetAutoMix(bool enabled) => _queue.SetAutoMix(enabled);

    /// <summary>Opt-in beat-aligned automatic tail transition. Manual mixes and the legacy fallback are unchanged.</summary>
    public void SetIntelligentAutoMix(bool enabled) => _queue.SetIntelligentAutoMix(enabled);

    /// <summary>Enables bounded pitch-preserving tempo/metrical alignment and intelligent manual starts.</summary>
    public void SetEnhancedIntelligentAutoMix(bool enabled) => _queue.SetEnhancedIntelligentAutoMix(enabled);

    /// <summary>Replans a staged successor after its current or incoming rhythm is explicitly revised.</summary>
    public void RefreshIntelligentAutoMixPlan() => _queue.RefreshIntelligentAutoMixPlan();

    /// <summary>Session-lifetime counts of actual automatic transitions begun while intelligent mode was enabled.</summary>
    public (long AlignedStarted, long FallbackStarted) IntelligentAutoMixCounts => _queue.IntelligentAutoMixCounts;

    /// <summary>Enables a bounded in-memory trace of subsequent intelligent automatic starts.
    /// Session-lifetime reason counters are independent of this diagnostic option.</summary>
    public void SetIntelligentAutoMixTraceEnabled(bool enabled) => _queue.SetIntelligentAutoMixTraceEnabled(enabled);

    /// <summary>Excludes previously recorded detailed trace entries without resetting operational counters.</summary>
    public void ClearIntelligentAutoMixTrace() => _queue.ClearIntelligentAutoMixTrace();

    /// <summary>Copies coherent reason counts and recent numeric transition evidence on the caller's thread.</summary>
    public IntelligentAutoMixDiagnostics CaptureIntelligentAutoMixDiagnostics() => _queue.CaptureIntelligentAutoMixDiagnostics();

    /// <summary>Applies the measured per-deck gain, with a short render-owned ramp on changes.</summary>
    public void SetLoudnessNormalization(bool enabled) => _queue.SetLoudnessNormalization(enabled);

    /// <summary>Repeats the current track at its end while allowing a manual track change.</summary>
    public void SetRepeatOne(bool enabled) => _queue.SetRepeatOne(enabled);

    /// <summary>Changes the master sound profile for output and spectrum analysis together.</summary>
    public void SetEqualizer(EqualizerSettings settings) => _equalizer.Configure(settings);

    /// <summary>Enables spectrum analysis for the active and subsequent output runs.</summary>
    public void SetSpectrumEnabled(bool enabled)
    {
        lock (_spectrumSettings)
        {
            _spectrumEnabled = enabled;
            Volatile.Read(ref _mix)?.SetSpectrumEnabled(enabled);
        }
    }

    /// <summary>Allows the queue to supply the next track, without interrupting a mix already under way.</summary>
    public void SetQueueEnabled(bool enabled) => _queue.SetQueueEnabled(enabled);

    /// <summary>Sets the maximum transition time. Zero switches at the end or when requested.</summary>
    public void SetCrossfadeDuration(int milliseconds) => _queue.SetCrossfadeDuration(milliseconds);

    /// <summary>Delays spectrum and presented deck state without touching audio playback.</summary>
    public void SetVisualDelay(int milliseconds) => SetVisualDelayCore(milliseconds, smooth: false);

    /// <summary>Converges on a new delay using the actual output clock without rewinding presentation.</summary>
    public void SetVisualDelayGradually(int milliseconds) => SetVisualDelayCore(milliseconds, smooth: true);

    private void SetVisualDelayCore(int milliseconds, bool smooth)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, 1500);
        lock (_spectrumSettings)
        {
            Volatile.Write(ref _visualDelayMilliseconds, milliseconds);
            Volatile.Read(ref _mix)?.SetVisualDelay(milliseconds, smooth);
        }
    }

    /// <summary>Sets playback speed by resampling the source PCM, which also changes pitch.</summary>
    public bool TrySetSpeed(CachedTrack track, double rate) => _queue.TrySetSpeed(track, rate);

    /// <summary>Queues a seek if the track is still current and outside a transition.</summary>
    public bool Seek(CachedTrack track, long frame) => _queue.TrySeek(track, frame);

    /// <summary>Fades the current output to silence while preserving the deck cursors for resume.</summary>
    public bool RequestPause(int milliseconds = DefaultFadeMilliseconds) => Volatile.Read(ref _mix)?.RequestPause(milliseconds) == true;

    /// <summary>Runs the native output and the spectrum reader until paused or the queue stops.</summary>
    public Task RunAsync(IAudioOutput output, CancellationToken token) =>
        RunAsync(output, DefaultFadeMilliseconds, token);

    public async Task RunAsync(IAudioOutput output, int startMilliseconds, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(startMilliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startMilliseconds, 3000);
        token.ThrowIfCancellationRequested();
        int previous = Interlocked.CompareExchange(ref _lifecycle, Running, Idle);
        ObjectDisposedException.ThrowIf(previous == Disposed, this);
        if (previous != Idle)
            throw new InvalidOperationException("The audio output is already running.");

        try
        {
            var mix = new MixedPlayback(_equalizer, startMilliseconds, _queue.Snapshot,
                () => _queue.Snapshot, () => Volatile.Read(ref _metrics), _pressure);
            _equalizer.Reset();
            using var stopSpectrum = CancellationTokenSource.CreateLinkedTokenSource(token);
            lock (_spectrumSettings)
            {
                mix.SetSpectrumEnabled(_spectrumEnabled);
                mix.SetVisualDelay(_visualDelayMilliseconds);
                Volatile.Write(ref _mix, mix);
            }
            var analysis = mix.RunSpectrumAsync(stopSpectrum.Token);
            try
            {
                await Task.Run(() => output.PlayAsync(mix, token), token).ConfigureAwait(false);
            }
            finally
            {
                stopSpectrum.Cancel();
                try { await analysis.ConfigureAwait(false); }
                catch (OperationCanceledException) when (stopSpectrum.IsCancellationRequested)
                {
                    // Closing the output also ends analysis.
                }
            }
        }
        finally
        {
            lock (_spectrumSettings) Volatile.Write(ref _mix, null);
            Volatile.Write(ref _lifecycle, Idle);
        }
    }

    /// <summary>Closes the cache readers. Await the active output before calling this method.</summary>
    /// <exception cref="InvalidOperationException">An output run is still active.</exception>
    public void Dispose()
    {
        int previous = Interlocked.CompareExchange(ref _lifecycle, Disposed, Idle);
        if (previous == Disposed) return;
        if (previous == Running)
            throw new InvalidOperationException("Stop and await the audio output before disposing the session.");
        _queue.Dispose();
    }
}

/// <summary>Output frames with source PCM, frames filled with silence, and shortfall chunks.</summary>
public readonly record struct PcmPrefetchStatistics(long SourceFrames, long SilenceFrames, long StarvedReads);






