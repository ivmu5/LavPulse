using Laveyana.Audio.Processing.Transitions;
using System.Numerics;
using System.Collections.Concurrent;

namespace Laveyana.Audio.Playback;

/// <summary>Describes a deck's track, position and physical input.</summary>
public readonly record struct PlayingTrack(CachedTrack Track, long Position, Deck Deck, double Speed = 1);

/// <summary>Shared tempo goal and actual deck clock. BPM is unavailable without a valid rhythm.</summary>
public readonly record struct MasterTempoStatus(bool Enabled, double? TargetBpm, double? EffectiveBpm,
    double CurrentRate, double? IncomingRate, bool IsConverging, bool PitchPreserved)
{
    public double GoalRate { get; init; } = 1;
}

/// <summary>Provides a consistent snapshot of the two decks and their pending transition.</summary>
public readonly record struct QueueSnapshot(PlayingTrack? Current, PlayingTrack? Incoming)
{
    /// <summary>Indicates that a requested transition is waiting for the next audio block.</summary>
    public bool MixPending { get; init; }

    public bool IsMixing => MixPending || Incoming.HasValue;
}

/// <summary>Single render owner with atomic state publication. Control edits may wait
/// for the current block; the renderer never acquires a control-thread monitor.</summary>
internal sealed class QueueSource(bool pcmPrefetch, Func<CachedTrack, DeckCursor, CachedPcmSource>? openSource)
    : IPcmSource, IDisposable
{
    // Preserve the production constructor. The optional stream factory is used
    // only during voice preparation, never on the render path.
    public QueueSource(bool pcmPrefetch = false) : this(pcmPrefetch, null) { }

    private struct State
    {
        public Voice? Current, Next;
        public int FadeLength, CrossfadeFrames;
        public bool Manual, AutoMix, IntelligentAutoMix, EnhancedIntelligentAutoMix, RepeatOne, QueueEnabled, Disposed, NormalizeLoudness, MasterTempo;
        public IntelligentAutoMixPlan? TransitionPlan;
        public IntelligentAutoMixStartReason TransitionRejection;
        public double Speed;
        public long? SeekFrame;
        public bool ManualDeckMode, ManualIncomingInitialized, ResetPreparedVoice;
        public long PreparedCue, ManualStartFrame;
        public double PreparedRate, ManualCurrentGoal;
    }

    private sealed class PlanPreparation
    {
        private CachedTrack? _outgoing, _incoming;
        private TrackBeatGrid? _outGrid, _inGrid;
        private int _maximum;
        private bool _enhanced, _masterTempo;
        private double _outgoingRate;
        private long? _manualPosition;
        private static readonly SemaphoreSlim AudioPreparationGate = new(1, 1);
        private IntelligentAutoMixPlan? _plan;
        private IntelligentAutoMixStartReason _rejection;

        public (IntelligentAutoMixPlan? Plan, IntelligentAutoMixStartReason Rejection) Get(
            CachedTrack outgoing, CachedTrack incoming, int maximum, bool enhanced, long? manualPosition = null, IntelligentAutoMixPlan? previous = null,
            double outgoingRate = 1, bool masterTempo = false)
        {
            var outGrid = outgoing.EffectiveRhythm;
            var inGrid = incoming.EffectiveRhythm;
            if (ReferenceEquals(_outgoing, outgoing) && ReferenceEquals(_incoming, incoming) &&
                ReferenceEquals(_outGrid, outGrid) && ReferenceEquals(_inGrid, inGrid) && _maximum == maximum &&
                _enhanced == enhanced && _manualPosition == manualPosition && _outgoingRate == outgoingRate && _masterTempo == masterTempo &&
                _plan?.PreparationCancellation?.IsCancellationRequested != true)
                return (_plan, _rejection);
            // A retry can invalidate an unpublished candidate.
            var superseded = _plan;
            _outgoing = outgoing;
            _incoming = incoming;
            _outGrid = outGrid;
            _inGrid = inGrid;
            _maximum = maximum;
            _enhanced = enhanced;
            _outgoingRate = outgoingRate;
            _masterTempo = masterTempo;
            _manualPosition = manualPosition;
            _plan = enhanced ? IntelligentAutoMixPlanner.PlanEnhanced(outgoing, incoming, outGrid, inGrid, maximum,
                    manualPosition, out _rejection, outgoingRate, masterTempo) :
                IntelligentAutoMixPlanner.Plan(outgoing, incoming, outGrid, inGrid, maximum, out _rejection);
            if (superseded?.PreparedAudio is not null &&
                !ReferenceEquals(superseded.PreparedAudio, previous?.PreparedAudio))
                superseded.PreparationCancellation?.Cancel();
            if (_plan is { RequiresPreparedAudio: true } adaptive)
            {
                if (previous is { PreparedAudio: { } prior } && previous.IsCurrent(outgoing, incoming) &&
                    previous.FadeFrames == adaptive.FadeFrames && previous.IncomingRate == adaptive.IncomingRate &&
                    previous.MasterTempo == adaptive.MasterTempo &&
                    previous.IncomingStartFrame == adaptive.IncomingStartFrame && !prior.IsCanceled &&
                    previous.PreparationCancellation?.IsCancellationRequested != true &&
                    (!prior.IsCompleted || previous.ReadyAudio is not null))
                    _plan = adaptive with { PreparedAudio = prior, PreparationCancellation = previous.PreparationCancellation };
                else
                {
                    var cancellation = new CancellationTokenSource();
                    var token = cancellation.Token;
                    // Serial DSP, cancellable obsolete work, bounded queue wait.
                    var audio = Task.Run(async () =>
                    {
                        try
                        {
                            if (!await AudioPreparationGate.WaitAsync(800, token).ConfigureAwait(false)) return null;
                            try { return AdaptiveMixAudio.TryPrepare(incoming, adaptive.FadeFrames, adaptive.IncomingRate,
                                adaptive.IncomingStartFrame, token, adaptive.MasterTempo); }
                            finally { AudioPreparationGate.Release(); }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
                    });
                    _plan = adaptive with { PreparedAudio = audio, PreparationCancellation = cancellation };
                }
            }
            return (_plan, _rejection);
        }
    }

    private static void PrepareTransition(ref State state, ref PlanPreparation? preparation)
    {
        // Do not turn a pending manual skip back into a tail plan.
        if (state.Manual || state.ManualDeckMode)
        {
            state.TransitionPlan = null;
            state.TransitionRejection = IntelligentAutoMixStartReason.NoPreparedPlan;
            return;
        }
        (state.TransitionPlan, state.TransitionRejection) = state.IntelligentAutoMix && state.FadeLength == 0 &&
            state.Current is { } current && state.Next is { } next
            ? (preparation ??= new()).Get(current.Track, next.Track, state.CrossfadeFrames, state.EnhancedIntelligentAutoMix, previous: state.TransitionPlan,
                outgoingRate: state.MasterTempo ? current.MasterGoal : 1, masterTempo: state.MasterTempo)
            : (null, IntelligentAutoMixStartReason.NoPreparedPlan);
    }

    // A render lease prevents control CAS from replacing or disposing a voice
    // in use. Transport fields are immutable within a publication.
    private sealed class Publication
    {
        private readonly FadePositions? _fade;
        private long _currentPosition;
        private int _replaceOnRender;

        public Publication(State state)
        {
            State = state;
            _currentPosition = state.SeekFrame ?? state.Current?.Cursor.Position ?? 0;
            if (state.FadeLength != 0 && state.Next is { } next)
                _fade = new(_currentPosition, next.Cursor.Position);
        }

        public readonly State State;

        public QueueSnapshot Snapshot
        {
            get
            {
                var (outgoing, incoming) = _fade?.Read() ?? (Volatile.Read(ref _currentPosition), 0L);
                return new(
                    State.Current is { } current ? new PlayingTrack(current.Track, outgoing, current.Deck, State.Speed * current.SpeedEstimate) : null,
                    _fade is not null && State.Next is { } next ? new PlayingTrack(next.Track, incoming, next.Deck, next.SpeedEstimate) : null)
                    { MixPending = State.Manual };
            }
        }

        public void PrepareControlEdit() => Interlocked.Exchange(ref _replaceOnRender, 1);

        public bool TryRefreshPosition()
        {
            // Order the position update before checking for a racing edit. A
            // control edit that missed this check will sample the new cursor.
            if (State.Current is { } current)
            {
                if (_fade is { } fade) fade.Write(current.Cursor.Position, State.Next!.Cursor.Position);
                else Interlocked.Exchange(ref _currentPosition, current.Cursor.Position);
            }
            return Volatile.Read(ref _replaceOnRender) == 0;
        }
    }

    // The render owner writes the inactive slot. Readers validate its stamp
    // across both loads because a slot can become inactive during a read.
    private sealed class FadePositions(long outgoing, long incoming)
    {
        private struct Slot
        {
            public long Stamp, Outgoing, Incoming;
        }

        private Slot _first = new() { Outgoing = outgoing, Incoming = incoming };
        private Slot _second;
        private int _active;

        private ref Slot At(int index) => ref (index == 0 ? ref _first : ref _second);

        public void Write(long outgoingPosition, long incomingPosition)
        {
            int index = 1 - _active;
            ref Slot slot = ref At(index);
            long stamp = Interlocked.Increment(ref slot.Stamp);
            Volatile.Write(ref slot.Outgoing, outgoingPosition);
            Volatile.Write(ref slot.Incoming, incomingPosition);
            Volatile.Write(ref slot.Stamp, stamp + 1);
            Volatile.Write(ref _active, index);
        }

        public (long Outgoing, long Incoming) Read()
        {
            var spin = new SpinWait();
            while (true)
            {
                ref Slot slot = ref At(Volatile.Read(ref _active));
                long stamp = Volatile.Read(ref slot.Stamp);
                if ((stamp & 1) == 0)
                {
                    long outgoingPosition = Volatile.Read(ref slot.Outgoing);
                    long incomingPosition = Volatile.Read(ref slot.Incoming);
                    Thread.MemoryBarrier();
                    if (stamp == Volatile.Read(ref slot.Stamp)) return (outgoingPosition, incomingPosition);
                }
                spin.SpinOnce();
            }
        }
    }

    // Reusable lease marker; only the single render owner publishes its predecessor.
    private static readonly Publication RenderLease = new(default);
    private Publication? _renderSnapshot;
    private int _renderOwner;
    private Publication _published = new(new State
    {
        AutoMix = true, QueueEnabled = true, Speed = 1, PreparedRate = 1, ManualCurrentGoal = 1,
        CrossfadeFrames = 6 * PlaybackFormat.SampleRate
    });
    private readonly ConcurrentQueue<Voice> _retired = new();
    private readonly float[] _other = new float[PlaybackFormat.BlockFrames * PlaybackFormat.Channels];

    private const int RecoveryFrames = 128;
    private int _recovery, _fadePosition; // Render-owner only.
    private long _readyFrames, _replacedFrames, _starvedReads;
    private readonly IntelligentAutoMixTrace _automix = new();
    // Only the render owner touches this reference until successful disposal.
    // It distinguishes a missed aligned boundary caused by PCM readiness from a seek.
    private IntelligentAutoMixPlan? _unreadyPlan;
    // Render-owner-only completion evidence for the currently traced fade.
    // Cumulative PCM counters are already maintained by WriteGap; a single
    // start/end subtraction avoids adding work to each rendered block.
    private long _activeTraceSequence, _traceStartReplacedFrames, _traceStartStarvedReads;

    internal (long AlignedStarted, long FallbackStarted) IntelligentAutoMixCounts => _automix.ReadCounts();

    internal void SetIntelligentAutoMixTraceEnabled(bool enabled) => _automix.SetTraceEnabled(enabled);

    internal void ClearIntelligentAutoMixTrace() => _automix.ClearTrace();

    internal IntelligentAutoMixDiagnostics CaptureIntelligentAutoMixDiagnostics() => _automix.ReadSnapshot();

    internal PcmPrefetchStatistics PrefetchStatistics => new(Interlocked.Read(ref _readyFrames),
        Interlocked.Read(ref _replacedFrames), Interlocked.Read(ref _starvedReads));

    public int SampleRate => PlaybackFormat.SampleRate;
    public QueueSnapshot Snapshot
    {
        get
        {
            var publication = Volatile.Read(ref _published);
            return ReferenceEquals(publication, RenderLease)
                ? Volatile.Read(ref _renderSnapshot)!.Snapshot : publication.Snapshot;
        }
    }

    internal PlayingTrack? PreparedDeck
    {
        get
        {
            var publication = Volatile.Read(ref _published);
            if (ReferenceEquals(publication, RenderLease)) publication = Volatile.Read(ref _renderSnapshot)!;
            var state = publication.State;
            return state.ManualDeckMode && state.FadeLength == 0 && state.Next is { } next
                ? new PlayingTrack(next.Track, state.PreparedCue, next.Deck, state.PreparedRate) : null;
        }
    }

    internal MasterTempoStatus MasterTempo
    {
        get
        {
            var publication = Volatile.Read(ref _published);
            if (ReferenceEquals(publication, RenderLease)) publication = Volatile.Read(ref _renderSnapshot)!;
            var state = publication.State;
            var snapshot = publication.Snapshot;
            double? native = snapshot.Current is { } playing && playing.Track.EffectiveRhythm is { HasBeatGrid: true } rhythm
                ? rhythm.BpmAt(playing.Position) : null;
            if (native is double bpm && (!double.IsFinite(bpm) || bpm <= 0)) native = null;
            double rate = snapshot.Current?.Speed ?? 1;
            double target = state.ManualDeckMode ? state.ManualCurrentGoal : state.MasterTempo ? state.Current?.MasterGoal ?? 1 : 1;
            return new(state.ManualDeckMode || state.MasterTempo, native * target, native * rate, rate,
                snapshot.Incoming?.Speed ?? (state.ManualDeckMode && state.Next is not null ? (double?)state.PreparedRate : null),
                Math.Abs(target - rate) > .001, state.Speed == 1) { GoalRate = target };
        }
    }

    private static bool CanAlign(State state, Voice current, IntelligentAutoMixPlan plan) =>
        state.Speed == 1 && !current.IsAdaptive &&
        plan.MasterTempo == state.MasterTempo &&
        Math.Abs(current.SpeedEstimate - plan.OutgoingRate) < .001 &&
        Math.Abs(current.MasterGoal - plan.OutgoingRate) < .001;

    /// <summary>Reads the current prepared preview without waiting for the render owner or replanning.</summary>
    internal IntelligentAutoMixPreview? MixPreview
    {
        get
        {
            var publication = Volatile.Read(ref _published);
            if (ReferenceEquals(publication, RenderLease)) publication = Volatile.Read(ref _renderSnapshot)!;
            var state = publication.State;
            if (state.Disposed || state.ManualDeckMode || !state.AutoMix || !state.IntelligentAutoMix || !state.QueueEnabled ||
                state.RepeatOne || state.Manual || state.FadeLength != 0 || state.Speed != 1 ||
                state.Current is not { } current || state.Next is not { } next ||
                state.TransitionPlan is not { Preview: { } preview } plan || !CanAlign(state, current, plan) ||
                !plan.IsCurrent(current.Track, next.Track) || plan.RequiresPreparedAudio && plan.ReadyAudio is null ||
                !ReferenceEquals(preview.Outgoing, current.Track) || !ReferenceEquals(preview.Incoming, next.Track))
                return null;
            // An unstarted successor cannot be sought or advanced. Use the published
            // outgoing position (including pending seeks), never a live source cursor.
            return publication.Snapshot.Current is { } playing && playing.Position <= preview.SelectedStartFrame
                ? preview : null;
        }
    }

    internal IntelligentMixStatus MixStatus
    {
        get
        {
            var publication = Volatile.Read(ref _published);
            if (ReferenceEquals(publication, RenderLease)) publication = Volatile.Read(ref _renderSnapshot)!;
            var state = publication.State;
            if (state.ManualDeckMode) return IntelligentMixStatus.ManualOnly;
            if (!state.IntelligentAutoMix) return IntelligentMixStatus.Disabled;
            if ((!state.AutoMix || state.RepeatOne) && !state.Manual) return IntelligentMixStatus.ManualOnly;
            if (!state.QueueEnabled || state.FadeLength != 0)
                return IntelligentMixStatus.Suspended;
            if (state.Current is not { } current || state.Next is not { } next)
                return IntelligentMixStatus.NoSuccessor;
            if (state.TransitionPlan is not { } plan)
                return new(state.TransitionRejection);
            if (!CanAlign(state, current, plan)) return IntelligentMixStatus.SpeedChanged;
            if (!plan.IsCurrent(current.Track, next.Track)) return new(IntelligentAutoMixStartReason.RhythmChanged);
            if (publication.Snapshot.Current is not { } playing || playing.Position > plan.StartFrame)
                return new(IntelligentAutoMixStartReason.MissedBoundary);
            if (plan.RequiresPreparedAudio && plan.ReadyAudio is null)
                return plan.PreparedAudio is { IsCompleted: false } ? IntelligentMixStatus.Preparing : IntelligentMixStatus.AudioUnavailable;
            return new(IntelligentAutoMixStartReason.Aligned, IncomingRate: plan.IncomingRate,
                OutgoingStride: plan.OutgoingStride, IncomingStride: plan.IncomingStride);
        }
    }

    private Publication WaitForIdle()
    {
        var spin = new SpinWait();
        while (true)
        {
            var publication = Volatile.Read(ref _published);
            if (!ReferenceEquals(publication, RenderLease)) return publication;
            spin.SpinOnce();
        }
    }

    private bool Publish(Publication expected, State state)
    {
        // Prevent reuse if rendering advances a cursor while this edit captures
        // its snapshot. CAS then rejects a publication built from that older state.
        expected.PrepareControlEdit();
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _published, new Publication(state), expected), expected))
            return false;
        var old = expected.State.TransitionPlan;
        if (old?.PreparedAudio is not null && !ReferenceEquals(old.PreparedAudio, state.TransitionPlan?.PreparedAudio))
            old.PreparationCancellation?.Cancel();
        return true;
    }

    internal void DrainRetired()
    {
        while (_retired.TryDequeue(out var voice)) voice.Dispose();
    }

    public void SetFirst(CachedTrack track)
    {
        DrainRetired();
        var initial = WaitForIdle().State;
        if (initial.Disposed || initial.Current is not null) return;
        Voice? replacement = new(track, Deck.A, pcmPrefetch, openSource);
        try
        {
            while (true)
            {
                var expected = WaitForIdle();
                var state = expected.State;
                if (state.Disposed || state.Current is not null) return;
                state.Current = replacement;
                if (!Publish(expected, state)) continue;
                replacement = null;
                return;
            }
        }
        finally { replacement?.Dispose(); }
    }

    public bool SetNext(CachedTrack? track, CachedTrack? expectedCurrent = null)
    {
        DrainRetired();
        var initial = WaitForIdle().State;
        if (!CanSetNext(initial, track, expectedCurrent)) return false;
        if (ReferenceEquals(initial.Next?.Track, track)) return true;
        Voice? replacement = track is null ? null : new Voice(track, Deck.A, pcmPrefetch, openSource);
        PlanPreparation? preparation = null;
        try
        {
            while (true)
            {
                var expected = WaitForIdle();
                var state = expected.State;
                if (!CanSetNext(state, track, expectedCurrent)) return false;
                if (ReferenceEquals(state.Next?.Track, track)) return true;
                if (replacement is not null)
                    replacement.Deck = state.Current!.Deck == Deck.A ? Deck.B : Deck.A;
                var previous = state.Next;
                state.Next = replacement;
                state.Manual = false;
                state.ResetPreparedVoice = false;
                InitializePreparedDeck(ref state);
                PrepareTransition(ref state, ref preparation);
                if (!Publish(expected, state)) continue;
                replacement = null;
                previous?.Dispose();
                return true;
            }
        }
        finally { replacement?.Dispose(); }
    }

    private static bool CanSetNext(State state, CachedTrack? track, CachedTrack? expectedCurrent) =>
        !state.Disposed && state.Current is not null && state.FadeLength == 0 &&
        !ReferenceEquals(state.Current.Track, track) &&
        (expectedCurrent is null || !state.Manual && ReferenceEquals(state.Current.Track, expectedCurrent));

    private bool Edit(Func<State, State?> edit)
    {
        DrainRetired();
        while (true)
        {
            var expected = WaitForIdle();
            if (expected.State.Disposed) return false;
            var changed = edit(expected.State);
            if (changed is not { } state) return false;
            if (Publish(expected, state)) return true;
        }
    }

    private static void InitializePreparedDeck(ref State state)
    {
        state.PreparedCue = 0;
        state.PreparedRate = 1;
        state.ManualIncomingInitialized = false;
        if (!state.ManualDeckMode || state.Next is not { } next || state.Current is not { } current) return;
        state.PreparedCue = ManualDeckTiming.InitialCue(next.Track);
        state.PreparedRate = ManualDeckTiming.MatchRate(current.Track, state.SeekFrame ?? current.Cursor.Position,
            state.ManualCurrentGoal, next.Track, state.PreparedCue);
    }

    public bool SetManualDeckMode(bool enabled)
    {
        PlanPreparation? preparation = null;
        return Edit(state =>
        {
            if (state.ManualDeckMode == enabled) return state;
            if (state.Manual || state.FadeLength != 0) return null;
            if (!enabled && state.ManualIncomingInitialized) state.ResetPreparedVoice = true;
            state.ManualDeckMode = enabled;
            state.ManualCurrentGoal = Math.Clamp(state.Speed * (state.Current?.SpeedEstimate ?? 1), .8, 1.2);
            state.Speed = 1;
            InitializePreparedDeck(ref state);
            PrepareTransition(ref state, ref preparation);
            return state;
        });
    }

    public bool TrySetPreparedRate(CachedTrack track, double rate)
    {
        if (!double.IsFinite(rate) || rate is < .8 or > 1.2) return false;
        return Edit(state =>
        {
            if (!state.ManualDeckMode || state.Manual || state.FadeLength != 0 ||
                !ReferenceEquals(state.Next?.Track, track)) return null;
            state.PreparedRate = rate;
            return state;
        });
    }

    public bool TrySetManualCurrentRate(CachedTrack track, double rate)
    {
        if (!double.IsFinite(rate) || rate is < .8 or > 1.2) return false;
        return Edit(state =>
        {
            if (!state.ManualDeckMode || state.Manual || state.FadeLength != 0 ||
                state.Current is not { } current || !ReferenceEquals(current.Track, track)) return null;
            state.ManualCurrentGoal = rate;
            if (state.Next is { } next)
                state.PreparedRate = ManualDeckTiming.MatchRate(track, state.SeekFrame ?? current.Cursor.Position,
                    rate, next.Track, state.PreparedCue);
            return state;
        });
    }

    public bool RequestMix()
    {
        PlanPreparation? preparation = null;
        long? requestedAt = null;
        return Edit(state =>
        {
            if (!state.QueueEnabled || state.Next is null || state.FadeLength != 0 || state.Manual && state.EnhancedIntelligentAutoMix) return null;
            if (state.ManualDeckMode && state.Manual) return null;
            state.Manual = true;
            if (state.ManualDeckMode)
            {
                if (state.Current is not { } active) return null;
                long position = state.SeekFrame ?? active.Cursor.Position;
                state.ManualStartFrame = ManualDeckTiming.NextStart(active.Track, position, state.ManualCurrentGoal);
                state.ManualIncomingInitialized = false;
                state.TransitionPlan = null;
                return state;
            }
            if (state.EnhancedIntelligentAutoMix && state.IntelligentAutoMix &&
                state.Current is { } current && !current.IsAdaptive && state.Speed == 1 &&
                Math.Abs(current.SpeedEstimate - current.MasterGoal) < .001)
            {
                requestedAt ??= state.SeekFrame ?? current.Cursor.Position;
                long position = state.SeekFrame ?? current.Cursor.Position;
                var prior = state.TransitionPlan;
                if (prior is not null && prior.IsCurrent(current.Track, state.Next.Track) &&
                    prior.StartFrame >= position && prior.StartFrame <= requestedAt.Value + PlaybackFormat.SampleRate * current.MasterGoal &&
                    CanAlign(state, current, prior) &&
                    (!prior.RequiresPreparedAudio || prior.ReadyAudio is not null))
                {
                    state.TransitionPlan = prior with { Manual = true };
                }
                else
                    (state.TransitionPlan, state.TransitionRejection) = (preparation ??= new()).Get(
                        current.Track, state.Next.Track, state.CrossfadeFrames, true, requestedAt, prior,
                        state.MasterTempo ? current.MasterGoal : 1, state.MasterTempo);
            }
            else if (state.EnhancedIntelligentAutoMix && state.IntelligentAutoMix)
            {
                state.TransitionPlan = null;
                state.TransitionRejection = IntelligentAutoMixStartReason.NoPreparedPlan;
            }
            return state;
        });
    }

    public void ConfigureMix(bool automatic, bool intelligent, int milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, 12000);
        int frames = PlaybackFormat.SampleRate * milliseconds / 1000;
        PlanPreparation? preparation = null;
        Edit(state =>
        {
            bool replan = state.IntelligentAutoMix != intelligent || state.EnhancedIntelligentAutoMix != intelligent ||
                state.CrossfadeFrames != frames;
            if (!replan && state.AutoMix == automatic) return null;
            state.AutoMix = automatic;
            state.IntelligentAutoMix = state.EnhancedIntelligentAutoMix = intelligent;
            state.CrossfadeFrames = frames;
            if (replan) PrepareTransition(ref state, ref preparation);
            return state;
        });
    }

    public void SetMasterTempoEnabled(bool enabled)
    {
        PlanPreparation? preparation = null;
        Edit(state =>
        {
            if (state.MasterTempo == enabled) return null;
            state.MasterTempo = enabled;
            PrepareTransition(ref state, ref preparation);
            return state;
        });
    }

    public void SetLoudnessNormalization(bool enabled) => Edit(state => { state.NormalizeLoudness = enabled; return state; });
    public void SetAutoMix(bool enabled) => Edit(state => { state.AutoMix = enabled; return state; });
    public void SetIntelligentAutoMix(bool enabled)
    {
        PlanPreparation? preparation = null;
        Edit(state =>
        {
            if (state.IntelligentAutoMix == enabled) return null;
            state.IntelligentAutoMix = enabled;
            PrepareTransition(ref state, ref preparation);
            return state;
        });
    }

    public void SetEnhancedIntelligentAutoMix(bool enabled)
    {
        PlanPreparation? preparation = null;
        Edit(state =>
        {
            if (state.EnhancedIntelligentAutoMix == enabled) return null;
            state.EnhancedIntelligentAutoMix = enabled;
            PrepareTransition(ref state, ref preparation);
            return state;
        });
    }

    public void RefreshIntelligentAutoMixPlan()
    {
        PlanPreparation? preparation = null;
        Edit(state =>
        {
            if (!state.IntelligentAutoMix || state.FadeLength != 0 || state.Next is null) return null;
            PrepareTransition(ref state, ref preparation);
            return state;
        });
    }

    public void SetRepeatOne(bool enabled) => Edit(state => { state.RepeatOne = enabled; return state; });
    public void SetQueueEnabled(bool enabled) => Edit(state =>
    {
        state.QueueEnabled = enabled;
        if (!enabled) { state.Manual = false; if (state.TransitionPlan is { Manual: true }) state.TransitionPlan = null; }
        return state;
    });
    public void SetCrossfadeDuration(int milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, 12000);
        int frames = PlaybackFormat.SampleRate * milliseconds / 1000;
        PlanPreparation? preparation = null;
        Edit(state =>
        {
            if (state.CrossfadeFrames == frames) return null;
            state.CrossfadeFrames = frames;
            PrepareTransition(ref state, ref preparation);
            return state;
        });
    }

    public bool TrySetSpeed(CachedTrack track, double rate)
    {
        if (!double.IsFinite(rate) || rate < .75 || rate > 1.25)
            throw new ArgumentOutOfRangeException(nameof(rate));
        return Edit(state =>
        {
            if (state.Current is not { } current || !ReferenceEquals(track, current.Track) ||
                state.Manual || state.FadeLength != 0 || state.ManualDeckMode || state.MasterTempo || current.HasStreamingTempo) return null;
            state.Speed = rate;
            return state;
        });
    }

    public bool TrySeek(CachedTrack track, long frame) => Edit(state =>
    {
        if (state.Manual || state.FadeLength != 0) return null;
        if (state.ManualDeckMode && state.Next is { } prepared && ReferenceEquals(prepared.Track, track))
        {
            state.PreparedCue = Math.Clamp(frame, 0, Math.Max(0, prepared.Cursor.Length - 1));
            return state;
        }
        if (state.Current is not { } current || !ReferenceEquals(track, current.Track)) return null;
        // Only the render owner applies this seek to the cursor.
        state.SeekFrame = Math.Clamp(frame, 0, current.Cursor.Length);
        return state;
    });

    /// <summary>Claims one render block using CAS; no monitor or control-side
    /// waiting, and reader retirement never closes a file on the render path.</summary>
    public int Read(Span<float> destination)
    {
        if (destination.Length % PlaybackFormat.Channels != 0)
            throw new ArgumentException("Queue reads require complete stereo frames.", nameof(destination));
        if (destination.IsEmpty) return 0;
        if (Interlocked.CompareExchange(ref _renderOwner, 1, 0) != 0)
            throw new InvalidOperationException("Concurrent queue render.");
        try
        {
            Publication expected;
            while (true)
            {
                expected = Volatile.Read(ref _published);
                if (expected.State.Disposed) return 0;
                Volatile.Write(ref _renderSnapshot, expected);
                if (ReferenceEquals(Interlocked.CompareExchange(ref _published, RenderLease, expected), expected)) break;
            }
            var state = expected.State;
            Voice? retired = null;
            try
            {
                if (_unreadyPlan is not null && !ReferenceEquals(_unreadyPlan, state.TransitionPlan))
                    _unreadyPlan = null;
                if (state.ResetPreparedVoice)
                {
                    state.Next?.ResetManualPreparation();
                    state.ResetPreparedVoice = false;
                }
                if (state.SeekFrame is long frame && state.Current is { } current)
                {
                    _unreadyPlan = null;
                    current.Reposition(frame);
                    state.SeekFrame = null;
                }
                return ReadBlock(destination, ref state, ref retired);
            }
            finally
            {
                if (retired is not null) _retired.Enqueue(retired);
                bool unchanged = retired is null && expected.State.SeekFrame is null &&
                    state.FadeLength == expected.State.FadeLength && state.Manual == expected.State.Manual &&
                    state.ManualIncomingInitialized == expected.State.ManualIncomingInitialized &&
                    state.ResetPreparedVoice == expected.State.ResetPreparedVoice;
                Volatile.Write(ref _published, unchanged && expected.TryRefreshPosition()
                    ? expected : new Publication(state));
            }
        }
        finally { Volatile.Write(ref _renderOwner, 0); }
    }

    private int ReadBlock(Span<float> destination, ref State state, ref Voice? retired)
    {
        int written = 0;
        while (state.Current is { } current && written < destination.Length / PlaybackFormat.Channels)
        {
            int requested = Math.Min(PlaybackFormat.BlockFrames,
                destination.Length / PlaybackFormat.Channels - written);
            var output = destination[(written * PlaybackFormat.Channels)..];
            if (state.ManualDeckMode)
            {
                if (!current.HasStreamingTempo && Math.Abs(state.ManualCurrentGoal - 1) > .0001)
                    current.BeginManualTempo(current.Cursor.Position, state.ManualCurrentGoal);
                else if (current.HasStreamingTempo) current.SetMasterGoal(state.ManualCurrentGoal);
            }
            else if (!state.MasterTempo && current.HasStreamingTempo) current.SetMasterGoal(1);
            long remaining = current.RemainingAtRate(state.Speed);
            bool autoAdvance = !state.ManualDeckMode && state.AutoMix && !state.RepeatOne;
            if ((state.QueueEnabled || state.FadeLength > 0) && state.Next is { } next)
            {
                bool waitingForIncoming = false;
                int automaticFrames = state.CrossfadeFrames;
                var plan = state.TransitionPlan;
                bool manualDeck = state.ManualDeckMode && state.Manual;
                if (manualDeck && !state.ManualIncomingInitialized)
                {
                    next.BeginManualTempo(state.PreparedCue, state.PreparedRate);
                    state.ManualIncomingInitialized = true;
                }
                bool manualPlan = !state.ManualDeckMode && state.Manual && state.EnhancedIntelligentAutoMix && plan is { Manual: true };
                bool aligned = (autoAdvance && !state.Manual || manualPlan) && state.FadeLength == 0 &&
                    state.IntelligentAutoMix && plan is not null && CanAlign(state, current, plan) &&
                    plan.IsCurrent(current.Track, next.Track) && current.Cursor.Position <= plan.StartFrame + (plan.MasterTempo ? 1 : 0) &&
                    next.Cursor.Position == 0 && next.RemainingAtRate(1) > plan.FadeFrames;
                long untilBoundary = aligned ? Math.Max(0, (long)Math.Ceiling((plan!.StartFrame - current.Cursor.Position) / plan.OutgoingRate)) : 0;
                if (aligned && !state.Manual) automaticFrames = plan!.FadeFrames;
                if (manualDeck)
                {
                    untilBoundary = Math.Max(0, (long)Math.Ceiling((state.ManualStartFrame - current.Cursor.Position) /
                        Math.Max(.8, current.SpeedEstimate)));
                    // Prewarm the incoming reader only after Enter, without advancing its audible cursor.
                    if (untilBoundary > 0) _ = next.ReadyFor(Math.Min(requested, PlaybackFormat.BlockFrames), 1);
                }
                bool manualReady = state.Manual && (manualDeck ? untilBoundary == 0 || remaining == 0 : !aligned || untilBoundary == 0);
                if (state.FadeLength == 0 && (manualReady || !state.Manual && autoAdvance &&
                    (aligned ? untilBoundary == 0 : remaining <= automaticFrames)))
                {
                    bool exact = aligned && untilBoundary == 0;
                    var audio = exact ? plan!.ReadyAudio : null;
                    bool audioReady = !exact || !plan!.RequiresPreparedAudio || audio is not null;
                    int wanted = exact ? plan!.FadeFrames : state.Manual ? state.CrossfadeFrames : automaticFrames;
                    int length = (int)Math.Min(wanted,
                        Math.Min(remaining, Math.Max(0, next.RemainingAtRate(1) - 1)));
                    // A non-unit nominal cursor can round the final native source frame.
                    // Preserve the complete prepared overlap if only one output frame is at issue.
                    if (exact && plan!.MasterTempo && audioReady && Math.Abs(length - plan.FadeFrames) <= 1)
                        length = plan.FadeFrames;
                    if (audio is null && !next.ReadyFor(Math.Min(requested, Math.Max(1, length)), 1))
                    {
                        waitingForIncoming = true;
                        if (exact) _unreadyPlan = plan;
                        if (remaining == 0)
                        {
                            WriteGap(output[..(requested * PlaybackFormat.Channels)]);
                            written += requested;
                            continue;
                        }
                    }
                    else
                    {
                        if (!state.ManualDeckMode && state.IntelligentAutoMix && (autoAdvance && !state.Manual || state.EnhancedIntelligentAutoMix && state.Manual))
                            RecordIntelligentStart(state, current, next, remaining, automaticFrames, length, exact && audioReady,
                                audioReady, exact && audioReady ? plan!.IncomingRate : 1);
                        _unreadyPlan = null;
                        state.Manual = false;
                        if (length < 2)
                        {
                            retired = Promote(ref state);
                            continue;
                        }
                        if (audio is not null && length == audio.FadeFrames)
                            next.BeginAdaptive(audio, state.MasterTempo && exact && audioReady ? plan!.IncomingRate : null);
                        state.FadeLength = length;
                        _fadePosition = 0;
                    }
                }

                if (state.FadeLength > 0)
                {
                    // Callers may request more than the native block size.
                    int frames = Math.Min(Math.Min(requested, _other.Length / PlaybackFormat.Channels),
                        state.FadeLength - _fadePosition);
                    var fade = output[..(frames * PlaybackFormat.Channels)];
                    if (!current.ReadyFor(frames, state.Speed) || !next.ReadyFor(frames, 1))
                    {
                        WriteGap(fade);
                        written += frames;
                        continue;
                    }
                    MixFade(current, next, fade, state.Speed, _fadePosition, state.FadeLength, state.NormalizeLoudness);
                    if (pcmPrefetch) CountReal(fade, frames);
                    written += frames;
                    _fadePosition += frames;
                    if (_fadePosition == state.FadeLength)
                    {
                        retired = Promote(ref state);
                    }
                    continue;
                }

                if (!waitingForIncoming)
                {
                    if (state.Manual && (aligned || manualDeck) && untilBoundary > 0)
                        requested = (int)Math.Min(requested, untilBoundary);
                    else if (autoAdvance && !state.Manual)
                        requested = (int)Math.Min(requested, aligned ? untilBoundary : Math.Max(0, remaining - automaticFrames));
                }
            }

            if (state.RepeatOne && remaining == 0 && current.Cursor.Length > 0)
            {
                current.Reposition(0);
                continue;
            }
            int read = current.ReadAtRate(output[..(requested * PlaybackFormat.Channels)], state.Speed);
            if (read == 0 && current.Starved && remaining > 0)
            {
                WriteGap(output[..(requested * PlaybackFormat.Channels)]);
                written += requested;
                continue;
            }
            var real = output[..(read * PlaybackFormat.Channels)];
            current.ApplyGain(real, state.NormalizeLoudness);
            if (pcmPrefetch) CountReal(real, read);
            written += read;
            if (read == 0)
            {
                break;
            }
        }

        return written;
    }

    private void RecordIntelligentStart(State state, Voice current, Voice next,
        long remaining, int automaticFrames, int length, bool aligned, bool audioReady, double appliedRate)
    {
        var plan = state.TransitionPlan;
        bool waited = plan is not null && ReferenceEquals(_unreadyPlan, plan);
        // Keep this diagnostic decision secondary to the original render rule.
        // An applied plan remains an aligned start even when a grid is revised
        // immediately after the eligibility check.
        IntelligentAutoMixStartReason reason =
            aligned && plan is not null && length == plan.FadeFrames ? IntelligentAutoMixStartReason.Aligned :
            !audioReady ? IntelligentAutoMixStartReason.OverlapChanged :
            state.Speed != 1 || ((state.MasterTempo || current.HasStreamingTempo) && plan is not null && !CanAlign(state, current, plan)) ? IntelligentAutoMixStartReason.SpeedChanged :
            plan is null ? state.TransitionRejection :
            !plan.IsCurrent(current.Track, next.Track) ? IntelligentAutoMixStartReason.RhythmChanged :
            next.Cursor.Position != 0 ? IntelligentAutoMixStartReason.SuccessorAdvanced :
            next.RemainingAtRate(1) <= plan.FadeFrames ? IntelligentAutoMixStartReason.SuccessorTooShort :
            current.Cursor.Position > plan.StartFrame ? waited ? IntelligentAutoMixStartReason.SuccessorNotReadyAtBoundary :
                IntelligentAutoMixStartReason.MissedBoundary :
            IntelligentAutoMixStartReason.OverlapChanged;

        _activeTraceSequence = _automix.Record(reason, state.CrossfadeFrames, length < 2 ? 0 : length, current.Cursor.Length,
            current.Cursor.Position, aligned && plan is not null && length == plan.FadeFrames ? plan.IncomingStartFrame : next.Cursor.Position, state.MasterTempo || current.HasStreamingTempo ? state.Speed * current.SpeedEstimate : state.Speed, waited, plan,
            plan is not null && !ReferenceEquals(plan.OutgoingRhythm, current.Track.Waveform.Rhythm),
            plan is not null && !ReferenceEquals(plan.IncomingRhythm, next.Track.Waveform.Rhythm),
            state.Manual, reason == IntelligentAutoMixStartReason.Aligned ? appliedRate : 1, audioReady, state.MasterTempo || current.HasStreamingTempo);
        if (_activeTraceSequence != 0)
        {
            _traceStartReplacedFrames = _replacedFrames;
            _traceStartStarvedReads = _starvedReads;
        }
    }

    private void WriteGap(Span<float> destination)
    {
        destination.Clear();
        Interlocked.Add(ref _replacedFrames, destination.Length / PlaybackFormat.Channels);
        Interlocked.Increment(ref _starvedReads);
        _recovery = RecoveryFrames;
    }

    private void CountReal(Span<float> samples, int frames)
    {
        Interlocked.Add(ref _readyFrames, frames);
        for (int i = 0; i < samples.Length && _recovery > 0; i += PlaybackFormat.Channels)
        {
            float gain = (RecoveryFrames - --_recovery) / (float)RecoveryFrames;
            samples[i] *= gain;
            samples[i + 1] *= gain;
        }
    }

    /// <summary>Applies a mirrored hyperbolic gain curve, normalized to keep the combined gain power constant.</summary>
    private void MixFade(Voice outgoing, Voice incoming, Span<float> buffer, double speed, int fadePosition, int fadeLength, bool normalize)
    {
        var second = _other.AsSpan(0, buffer.Length);
        int outFrames = outgoing.ReadAtRate(buffer, speed);
        int inFrames = incoming.ReadAtRate(second, 1);
        buffer[(outFrames * PlaybackFormat.Channels)..].Clear();
        second[(inFrames * PlaybackFormat.Channels)..].Clear();
        outgoing.ApplyGain(buffer, normalize);
        incoming.ApplyGain(second, normalize);
        HyperbolicFade.Mix(buffer, second, fadePosition, fadeLength);
    }

    /// <summary>Transfers ownership of the incoming reader to the current deck.</summary>
    private Voice? Promote(ref State state)
    {
        var previous = state.Current;
        state.Current = state.Next;
        if (state.ManualDeckMode) state.ManualCurrentGoal = state.PreparedRate;
        if (state.Current is { HasStreamingTempo: true } promoted)
        {
            double rate = promoted.MasterGoal;
            promoted.SetMasterGoal(state.ManualDeckMode || state.MasterTempo && Math.Abs(rate - 1) <= .12 ? rate : 1);
        }
        state.Next = null;
        state.ManualIncomingInitialized = false;
        state.PreparedCue = 0;
        state.PreparedRate = 1;
        state.TransitionPlan = null;
        state.TransitionRejection = IntelligentAutoMixStartReason.NoPreparedPlan;
        state.FadeLength = 0;
        state.Speed = 1;
        state.SeekFrame = null;
        if (_activeTraceSequence != 0)
        {
            _automix.RecordCompletion(_activeTraceSequence, _replacedFrames - _traceStartReplacedFrames,
                _starvedReads - _traceStartStarvedReads);
            _activeTraceSequence = 0;
        }
        return previous;
    }

    public void Dispose()
    {
        while (true)
        {
            var expected = WaitForIdle();
            var state = expected.State;
            if (state.Disposed) break;
            var current = state.Current;
            var next = state.Next;
            state.Disposed = true;
            state.Current = state.Next = null;
            state.TransitionPlan = null;
            state.Manual = false;
            state.SeekFrame = null;
            state.FadeLength = 0;
            if (!Publish(expected, state)) continue;
            _unreadyPlan = null;
            _activeTraceSequence = 0; // Disposal is not a successful promotion.
            current?.Dispose();
            next?.Dispose();
            break;
        }
        DrainRetired();
    }

    private sealed class Voice : IDisposable
    {
        public Voice(CachedTrack track, Deck deck, bool pcmPrefetch,
            Func<CachedTrack, DeckCursor, CachedPcmSource>? openSource)
        {
            Track = track;
            Deck = deck;
            Cursor = new DeckCursor(track.Waveform.TotalFrames, 0);
            Source = openSource is null ? new CachedPcmSource(track.Path, Cursor, pcmPrefetch) : openSource(track, Cursor);
            float? db = track.Waveform.MusicProfile?.Loudness?.RecommendedGainDb();
            _normalizedGain = db is float v && float.IsFinite(v) ? MathF.Pow(10, Math.Clamp(v,-60,6)/20) : 1;
        }
        private readonly float _normalizedGain;
        private float _gain = 1;
        private bool _hasRendered;

        // Only the render owner mutates the ramp. No allocations or gain
        // conversion during reading. Newly audible decks start at target gain.
        public void ApplyGain(Span<float> samples, bool enabled)
        {
            if (samples.IsEmpty) return;
            float target = enabled ? _normalizedGain : 1;
            if (!_hasRendered) { _gain = target; _hasRendered = true; }
            int i=0;
            for (; i<samples.Length && _gain!=target; i+=2)
            {
                _gain += (target-_gain)*.001f;
                if (Math.Abs(target-_gain)<.00001f) _gain=target;
                samples[i]*=_gain;
                samples[i+1]*=_gain;
            }
            if (_gain==1) return;
            if (Vector.IsHardwareAccelerated)
            {
                var gain = new Vector<float>(_gain);
                int width = Vector<float>.Count;
                for (; i<=samples.Length-width; i+=width)
                    (new Vector<float>(samples[i..])*gain).CopyTo(samples[i..]);
            }
            for (;i<samples.Length;i++) samples[i]*=_gain;
        }

        public CachedTrack Track { get; }
        public Deck Deck { get; set; }
        public DeckCursor Cursor { get; }
        public CachedPcmSource Source { get; }
        private AdaptiveMixAudio? _adaptive;
        private int _adaptivePosition;
        private readonly StreamingTempoAudio _tempo = new();
        private int _streaming;
        private double _masterGoal = 1;
        private double _speedEstimate = 1;
        public bool HasStreamingTempo => Volatile.Read(ref _streaming) != 0;
        public double MasterGoal => Volatile.Read(ref _masterGoal);
        public bool Starved => HasStreamingTempo && !IsAdaptive ? _tempo.Starved : Source.Starved;
        public void SetMasterGoal(double rate) => Volatile.Write(ref _masterGoal, rate);
        public bool IsAdaptive => Volatile.Read(ref _adaptive) is not null;
        public double SpeedEstimate => Volatile.Read(ref _speedEstimate);

        public void ResetManualPreparation()
        {
            Volatile.Write(ref _streaming, 0);
            SetMasterGoal(1);
            Reposition(0);
        }

        public void BeginManualTempo(long frame, double rate)
        {
            Volatile.Write(ref _adaptive, null);
            SetMasterGoal(rate);
            if (Math.Abs(rate - 1) < .000001)
            {
                // A native-rate prepared deck needs no pitch-preserving DSP.
                Volatile.Write(ref _streaming, 0);
                Source.Reposition(frame);
            }
            else
            {
                _tempo.Begin(Source, frame, rate);
                Volatile.Write(ref _streaming, 1);
            }
            Volatile.Write(ref _speedEstimate, rate);
        }

        public void BeginAdaptive(AdaptiveMixAudio audio, double? retainRate = null)
        {
            _adaptivePosition = 0;
            if (retainRate is double rate)
            {
                SetMasterGoal(rate);
                _tempo.Begin(Source, audio.EndSourceFrame, rate);
                Volatile.Write(ref _streaming, 1);
            }
            else
            {
                // Prepare the native reader for the exact end of the release while playing the buffer.
                Source.Reposition(audio.EndSourceFrame);
            }
            Cursor.Report(audio.StartSourceFrame, Cursor.Pending);
            Volatile.Write(ref _speedEstimate, (audio.SourceFrameAt(PlaybackFormat.BlockFrames) - audio.StartSourceFrame) / (double)PlaybackFormat.BlockFrames);
            Volatile.Write(ref _adaptive, audio);
        }

        public void Reposition(long frame)
        {
            Volatile.Write(ref _adaptive, null);
            if (HasStreamingTempo)
            {
                _tempo.Begin(Source, frame, SpeedEstimate);
            }
            else
            {
                Volatile.Write(ref _speedEstimate, 1);
                Source.Reposition(frame);
            }
        }

        public long RemainingAtRate(double rate)
        {
            if (_adaptive is not { } audio) return HasStreamingTempo ? _tempo.Remaining(Cursor.Length, MasterGoal) : Source.RemainingAtRate(rate);
            if (rate != 1) { Reposition(Cursor.Position); return Source.RemainingAtRate(rate); }
            return audio.OutputFrames - _adaptivePosition + (HasStreamingTempo ? _tempo.Remaining(Cursor.Length, MasterGoal) : Cursor.Length - audio.EndSourceFrame);
        }

        public bool ReadyFor(int frames, double rate)
        {
            if (_adaptive is not { } audio) return HasStreamingTempo ? _tempo.ReadyFor(Source, Cursor, frames, MasterGoal) : Source.ReadyFor(frames, rate);
            if (rate != 1) { Reposition(Cursor.Position); return Source.ReadyFor(frames, rate); }
            int tail = frames - (audio.OutputFrames - _adaptivePosition);
            return tail <= 0 || (HasStreamingTempo ? ReadyStreamingTail(audio, tail) : Source.ReadyFor(tail, 1));
        }

        private bool ReadyStreamingTail(AdaptiveMixAudio audio, int frames)
        {
            bool ready = _tempo.ReadyFor(Source, Cursor, frames, MasterGoal);
            Cursor.Report(audio.SourceFrameAt(_adaptivePosition), Cursor.Pending);
            return ready;
        }

        private int ReadStreaming(Span<float> target)
        {
            int read = _tempo.Read(Source, Cursor, target, MasterGoal);
            Volatile.Write(ref _speedEstimate, _tempo.Speed);
            return read;
        }

        public int ReadAtRate(Span<float> target, double rate)
        {
            if (_adaptive is not { } audio) return HasStreamingTempo ? ReadStreaming(target) : Source.ReadAtRate(target, rate);
            if (rate != 1) { Reposition(Cursor.Position); return Source.ReadAtRate(target, rate); }
            int frames = Math.Min(target.Length / PlaybackFormat.Channels, audio.OutputFrames - _adaptivePosition);
            audio.Samples.AsSpan(_adaptivePosition * PlaybackFormat.Channels, frames * PlaybackFormat.Channels).CopyTo(target);
            int before = _adaptivePosition;
            _adaptivePosition += frames;
            long position = audio.SourceFrameAt(_adaptivePosition);
            Cursor.Report(position, Cursor.Pending);
            if (_adaptivePosition == audio.OutputFrames)
            {
                Volatile.Write(ref _adaptive, null);
                Volatile.Write(ref _speedEstimate, HasStreamingTempo ? _tempo.Speed : 1);
                int extra = target.Length / PlaybackFormat.Channels - frames;
                if (extra > 0) frames += HasStreamingTempo ? ReadStreaming(target[(frames * PlaybackFormat.Channels)..]) :
                    Source.ReadAtRate(target[(frames * PlaybackFormat.Channels)..], 1);
            }
            else if (frames > 0)
                Volatile.Write(ref _speedEstimate, (position - audio.SourceFrameAt(before)) / (double)frames);
            return frames;
        }

        public void Dispose() => Source.Dispose();
    }
}






