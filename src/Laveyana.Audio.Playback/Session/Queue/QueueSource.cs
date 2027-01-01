using Laveyana.Audio.Processing.Transitions;
using System.Numerics;
using System.Collections.Concurrent;

namespace Laveyana.Audio.Playback;

/// <summary>Describes a deck's track, position and physical input.</summary>
public readonly record struct PlayingTrack(CachedTrack Track, long Position, Deck Deck, double Speed = 1);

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
        public bool Manual, AutoMix, IntelligentAutoMix, RepeatOne, QueueEnabled, Disposed, NormalizeLoudness;
        public IntelligentAutoMixPlan? TransitionPlan;
        public IntelligentAutoMixStartReason TransitionRejection;
        public double Speed;
        public long? SeekFrame;
    }

    private sealed class PlanPreparation
    {
        private CachedTrack? _outgoing, _incoming;
        private TrackBeatGrid? _outGrid, _inGrid;
        private int _maximum;
        private IntelligentAutoMixPlan? _plan;
        private IntelligentAutoMixStartReason _rejection;

        public (IntelligentAutoMixPlan? Plan, IntelligentAutoMixStartReason Rejection) Get(
            CachedTrack outgoing, CachedTrack incoming, int maximum)
        {
            var outGrid = outgoing.EffectiveRhythm;
            var inGrid = incoming.EffectiveRhythm;
            if (ReferenceEquals(_outgoing, outgoing) && ReferenceEquals(_incoming, incoming) &&
                ReferenceEquals(_outGrid, outGrid) && ReferenceEquals(_inGrid, inGrid) && _maximum == maximum)
                return (_plan, _rejection);
            _outgoing = outgoing;
            _incoming = incoming;
            _outGrid = outGrid;
            _inGrid = inGrid;
            _maximum = maximum;
            _plan = IntelligentAutoMixPlanner.Plan(outgoing, incoming, outGrid, inGrid, maximum, out _rejection);
            return (_plan, _rejection);
        }
    }

    private static void PrepareTransition(ref State state, ref PlanPreparation? preparation)
    {
        (state.TransitionPlan, state.TransitionRejection) = state.IntelligentAutoMix && state.FadeLength == 0 &&
            state.Current is { } current && state.Next is { } next
            ? (preparation ??= new()).Get(current.Track, next.Track, state.CrossfadeFrames)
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
                    State.Current is { } current ? new PlayingTrack(current.Track, outgoing, current.Deck, State.Speed) : null,
                    _fade is not null && State.Next is { } next ? new PlayingTrack(next.Track, incoming, next.Deck) : null)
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
        AutoMix = true, QueueEnabled = true, Speed = 1,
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

    /// <summary>Reads the current prepared preview without waiting for the render owner or replanning.</summary>
    internal IntelligentAutoMixPreview? MixPreview
    {
        get
        {
            var publication = Volatile.Read(ref _published);
            if (ReferenceEquals(publication, RenderLease)) publication = Volatile.Read(ref _renderSnapshot)!;
            var state = publication.State;
            if (state.Disposed || !state.AutoMix || !state.IntelligentAutoMix || !state.QueueEnabled ||
                state.RepeatOne || state.Manual || state.FadeLength != 0 || state.Speed != 1 ||
                state.Current is not { } current || state.Next is not { } next ||
                state.TransitionPlan is not { Preview: { } preview } plan ||
                !plan.IsCurrent(current.Track, next.Track) ||
                !ReferenceEquals(preview.Outgoing, current.Track) || !ReferenceEquals(preview.Incoming, next.Track))
                return null;
            // An unstarted successor cannot be sought or advanced. Use the published
            // outgoing position (including pending seeks), never a live source cursor.
            return publication.Snapshot.Current is { } playing && playing.Position <= preview.SelectedStartFrame
                ? preview : null;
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
        return ReferenceEquals(Interlocked.CompareExchange(ref _published, new Publication(state), expected), expected);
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

    public bool RequestMix() => Edit(state =>
    {
        if (!state.QueueEnabled || state.Next is null || state.FadeLength != 0) return null;
        state.Manual = true;
        return state;
    });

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
        if (!enabled) state.Manual = false;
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
                state.Manual || state.FadeLength != 0) return null;
            state.Speed = rate;
            return state;
        });
    }

    public bool TrySeek(CachedTrack track, long frame) => Edit(state =>
    {
        if (state.Current is not { } current || !ReferenceEquals(track, current.Track) ||
            state.Manual || state.FadeLength != 0) return null;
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
                if (state.SeekFrame is long frame && state.Current is { } current)
                {
                    _unreadyPlan = null;
                    current.Source.Reposition(frame);
                    state.SeekFrame = null;
                }
                return ReadBlock(destination, ref state, ref retired);
            }
            finally
            {
                if (retired is not null) _retired.Enqueue(retired);
                bool unchanged = retired is null && expected.State.SeekFrame is null &&
                    state.FadeLength == expected.State.FadeLength && state.Manual == expected.State.Manual;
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
            long remaining = current.Source.RemainingAtRate(state.Speed);
            bool autoAdvance = state.AutoMix && !state.RepeatOne;
            if ((state.QueueEnabled || state.FadeLength > 0) && state.Next is { } next)
            {
                bool waitingForIncoming = false;
                int automaticFrames = state.CrossfadeFrames;
                bool aligned = false;
                // The render owner consumes only a precomputed, still-current
                // decision. A seek past the boundary, speed change, revised
                // rhythm or unready successor falls back to the original fade.
                if (autoAdvance && !state.Manual && state.FadeLength == 0 && state.IntelligentAutoMix &&
                    state.Speed == 1 && state.TransitionPlan is { } plan &&
                    remaining >= plan.FadeFrames && plan.IsCurrent(current.Track, next.Track) &&
                    next.Cursor.Position == 0 && next.Source.RemainingAtRate(1) > plan.FadeFrames)
                {
                    automaticFrames = plan.FadeFrames;
                    aligned = true;
                }
                if (state.FadeLength == 0 && (state.Manual || autoAdvance && remaining <= automaticFrames))
                {
                    int length = (int)Math.Min(state.Manual ? state.CrossfadeFrames : automaticFrames,
                        Math.Min(remaining, Math.Max(0, next.Source.RemainingAtRate(1) - 1)));
                    if (!next.Source.ReadyFor(Math.Min(requested, Math.Max(1, length)), 1))
                    {
                        waitingForIncoming = true;
                        if (aligned && remaining == automaticFrames) _unreadyPlan = state.TransitionPlan;
                        if (remaining == 0)
                        {
                            WriteGap(output[..(requested * PlaybackFormat.Channels)]);
                            written += requested;
                            continue;
                        }
                    }
                    else
                    {
                        if (state.IntelligentAutoMix && autoAdvance && !state.Manual)
                        {
                            RecordIntelligentStart(state, current, next, remaining, automaticFrames, length, aligned);
                        }
                        _unreadyPlan = null;
                        state.Manual = false;
                        if (length < 2)
                        {
                            retired = Promote(ref state);
                            continue;
                        }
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
                    if (!current.Source.ReadyFor(frames, state.Speed) || !next.Source.ReadyFor(frames, 1))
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

                if (autoAdvance && !waitingForIncoming)
                {
                    requested = (int)Math.Min(requested, remaining - automaticFrames);
                }
            }

            if (state.RepeatOne && remaining == 0 && current.Cursor.Length > 0)
            {
                current.Source.Reposition(0);
                continue;
            }
            int read = current.Source.ReadAtRate(output[..(requested * PlaybackFormat.Channels)], state.Speed);
            if (read == 0 && current.Source.Starved)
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
        long remaining, int automaticFrames, int length, bool aligned)
    {
        var plan = state.TransitionPlan;
        bool waited = plan is not null && ReferenceEquals(_unreadyPlan, plan);
        // Keep this diagnostic decision secondary to the original render rule.
        // An applied plan remains an aligned start even when a grid is revised
        // immediately after the eligibility check.
        IntelligentAutoMixStartReason reason =
            aligned && remaining == automaticFrames && length == automaticFrames ? IntelligentAutoMixStartReason.Aligned :
            state.Speed != 1 ? IntelligentAutoMixStartReason.SpeedChanged :
            plan is null ? state.TransitionRejection :
            !plan.IsCurrent(current.Track, next.Track) ? IntelligentAutoMixStartReason.RhythmChanged :
            next.Cursor.Position != 0 ? IntelligentAutoMixStartReason.SuccessorAdvanced :
            next.Source.RemainingAtRate(1) <= plan.FadeFrames ? IntelligentAutoMixStartReason.SuccessorTooShort :
            remaining < plan.FadeFrames ? waited ? IntelligentAutoMixStartReason.SuccessorNotReadyAtBoundary :
                IntelligentAutoMixStartReason.MissedBoundary :
            IntelligentAutoMixStartReason.OverlapChanged;

        _activeTraceSequence = _automix.Record(reason, state.CrossfadeFrames, length < 2 ? 0 : length, current.Cursor.Length,
            current.Cursor.Position, next.Cursor.Position, state.Speed, waited, plan,
            plan is not null && !ReferenceEquals(plan.OutgoingRhythm, current.Track.Waveform.Rhythm),
            plan is not null && !ReferenceEquals(plan.IncomingRhythm, next.Track.Waveform.Rhythm));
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
        int outFrames = outgoing.Source.ReadAtRate(buffer, speed);
        int inFrames = incoming.Source.ReadAtRate(second, 1);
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
        state.Next = null;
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
        public void Dispose() => Source.Dispose();
    }
}


