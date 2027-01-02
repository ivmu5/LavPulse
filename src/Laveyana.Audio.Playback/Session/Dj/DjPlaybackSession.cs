using Laveyana.Audio.Playback.Telemetry;

namespace Laveyana.Audio.Playback;

/// <summary>Four physical decks, ordered from the far left to the far right.</summary>
public enum DjDeck { A, B, C, D }

public readonly record struct DjDeckState(CachedTrack? Track, long Position, double Rate, double ActualRate,
    float Volume, bool IsPlaying);

public readonly record struct DjDeckSnapshot(DjDeckState A, DjDeckState B, DjDeckState C, DjDeckState D)
{
    public DjDeckState this[DjDeck deck] => deck switch
    {
        DjDeck.A => A, DjDeck.B => B, DjDeck.C => C, DjDeck.D => D,
        _ => throw new ArgumentOutOfRangeException(nameof(deck))
    };
}

/// <summary>Independent DJ transport. Prepared decks are stationary and silent until explicitly started.
/// The output stays open across pauses; callers cancel and join it before disposal.</summary>
public sealed class DjPlaybackSession : IAudioRenderSource, IDisposable
{
    private sealed record Slot(Voice? Voice, long Cue, int SeekVersion, double Rate, float Volume, bool Playing);
    private sealed record Publication(Slot[] Slots, bool Disposed = false);
    private static readonly Publication Lease = new([]);
    private Publication _published = new(Enumerable.Range(0, 4)
        .Select(_ => new Slot(null, 0, 0, 1, .75f, false)).ToArray());
    private Publication? _renderSnapshot;
    private readonly float[] _scratch = new float[PlaybackFormat.BlockFrames * PlaybackFormat.Channels];
    private readonly AudioPresentationHistory<DjDeckSnapshot> _presentation = new(default);
    private int _running;
    private int _renderOwner;

    private static int Index(DjDeck deck) => (uint)deck < 4 ? (int)deck :
        throw new ArgumentOutOfRangeException(nameof(deck));

    private Publication CurrentPublication()
    {
        var current = Volatile.Read(ref _published);
        return ReferenceEquals(current, Lease) ? Volatile.Read(ref _renderSnapshot)! : current;
    }

    private Publication WaitForIdle()
    {
        var spin = new SpinWait();
        while (true)
        {
            var current = Volatile.Read(ref _published);
            if (!ReferenceEquals(current, Lease)) return current;
            spin.SpinOnce();
        }
    }

    private static DjDeckState Describe(Slot slot)
    {
        if (slot.Voice is not { } voice) return new(null, 0, 1, 1, slot.Volume, false);
        bool applied = Volatile.Read(ref voice.AppliedSeek) == slot.SeekVersion;
        long position = applied ? voice.Cursor.Position : slot.Cue;
        bool playing = slot.Playing && position < voice.Cursor.Length;
        return new(voice.Track, position, slot.Rate, playing && applied ? voice.ActualRate : slot.Rate, slot.Volume, playing);
    }

    private static DjDeckSnapshot Capture(Publication publication) =>
        new(Describe(publication.Slots[0]), Describe(publication.Slots[1]),
            Describe(publication.Slots[2]), Describe(publication.Slots[3]));

    public DjDeckSnapshot Snapshot => Capture(CurrentPublication());

    /// <summary>Audio-device-position history, for presentation and beat taps.</summary>
    public DjDeckSnapshot PresentedSnapshot => _presentation.Read();

    public void SetVisualDelay(int milliseconds) =>
        _presentation.SetDelay(PlaybackFormat.SampleRate * (long)Math.Clamp(milliseconds, 0, 1500) / 1000);

    private bool Edit(DjDeck deck, Func<Slot, Publication, Slot?> change)
    {
        int i = Index(deck);
        while (true)
        {
            var before = WaitForIdle();
            if (before.Disposed) return false;
            var old = before.Slots[i];
            if (change(old, before) is not { } next) return false;
            var slots = (Slot[])before.Slots.Clone();
            slots[i] = next;
            var after = new Publication(slots);
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _published, after, before), before)) continue;
            if (!ReferenceEquals(old.Voice, next.Voice)) old.Voice?.Dispose();
            return true;
        }
    }

    /// <summary>Loads a silent deck. Refuses replacement of a playing deck to avoid cutting its audio.</summary>
    public bool Load(DjDeck deck, CachedTrack track, DjDeck? reference = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        int i = Index(deck);
        if (track.Waveform.TotalFrames <= 0) return false;
        long cue = ManualDeckTiming.InitialCue(track);
        Voice? replacement = new(track, cue);
        try
        {
            bool loaded = Edit(deck, (old, all) =>
            {
                if (Describe(old).IsPlaying) return null;
                double rate = 1;
                DjDeckState target = default;
                if (reference is { } explicitDeck && explicitDeck != deck)
                    target = Describe(all.Slots[Index(explicitDeck)]);
                if (!target.IsPlaying)
                    for (int n = 0; n < 4; n++)
                        if (n != i && Describe(all.Slots[n]) is { IsPlaying: true } active)
                        { target = active; break; }
                if (target is { Track: { } source, IsPlaying: true })
                    rate = ManualDeckTiming.MatchRate(source, target.Position, target.Rate, track, cue);
                return new Slot(replacement, cue, 0, rate, old.Volume, false);
            });
            if (loaded) replacement = null;
            return loaded;
        }
        finally { replacement?.Dispose(); }
    }

    public bool SetPlaying(DjDeck deck, bool playing) => Edit(deck, (slot, _) =>
    {
        if (slot.Voice is not { } voice) return null;
        if (!playing) return slot with { Playing = false };
        if (Describe(slot).Position >= voice.Cursor.Length)
            return slot with { Playing = true, Cue = ManualDeckTiming.InitialCue(voice.Track), SeekVersion = unchecked(slot.SeekVersion + 1) };
        return slot with { Playing = true };
    });

    public bool Seek(DjDeck deck, long frame) => Edit(deck, (slot, _) =>
        slot.Voice is { } voice ? slot with
        {
            Cue = Math.Clamp(frame, 0, Math.Max(0, voice.Cursor.Length - 1)),
            SeekVersion = unchecked(slot.SeekVersion + 1)
        } : null);

    public bool SetRate(DjDeck deck, double rate) => double.IsFinite(rate) && rate is >= .8 and <= 1.2 &&
        Edit(deck, (slot, _) => slot.Voice is null ? null : slot with { Rate = rate });

    public bool SetVolume(DjDeck deck, float volume) => float.IsFinite(volume) && volume is >= 0 and <= 1 &&
        Edit(deck, (slot, _) => slot with { Volume = volume });

    public bool SyncTempo(DjDeck deck)
    {
        int i = Index(deck);
        return Edit(deck, (slot, all) =>
        {
            var own = Describe(slot);
            if (own.Track is not { } incoming) return null;
            for (int n = 0; n < 4; n++)
                if (n != i && Describe(all.Slots[n]) is { IsPlaying: true, Track: { } outgoing } active)
                    return slot with { Rate = ManualDeckTiming.MatchRate(outgoing, active.Position, active.Rate, incoming, own.Position) };
            return null;
        });
    }

    public async Task RunAsync(IAudioOutput output, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (Interlocked.Exchange(ref _running, 1) != 0) throw new InvalidOperationException("DJ output already started.");
        await output.PlayAsync(this, token).ConfigureAwait(false);
    }

    public void ReportOutputPosition(long playedFrames) => _presentation.ReportOutputPosition(playedFrames);

    public int Render(Span<float> buffer)
    {
        if (buffer.Length > _scratch.Length || buffer.Length % PlaybackFormat.Channels != 0)
            throw new ArgumentException("Expected a complete stereo playback block.", nameof(buffer));
        if (buffer.IsEmpty) return 0;
        if (Interlocked.CompareExchange(ref _renderOwner, 1, 0) != 0)
            throw new InvalidOperationException("Concurrent DJ render.");
        try
        {
            Publication before;
            while (true)
            {
                before = Volatile.Read(ref _published);
                if (before.Disposed) return 0;
                Volatile.Write(ref _renderSnapshot, before);
                if (ReferenceEquals(Interlocked.CompareExchange(ref _published, Lease, before), before)) break;
            }
            try
            {
                buffer.Clear();
                var part = _scratch.AsSpan(0, buffer.Length);
                foreach (var slot in before.Slots)
                {
                    if (slot.Voice is not { } voice || !slot.Playing) continue;
                    int count = voice.Read(slot, part);
                    voice.AddTo(buffer[..(count * PlaybackFormat.Channels)], part, slot.Volume);
                }
                // Independent gains, with a bounded master signal. No allocation,
                // decoder creation, or disposal on the audio thread.
                for (int n = 0; n < buffer.Length; n++) buffer[n] = Math.Clamp(buffer[n], -1f, 1f);
                int frames = buffer.Length / PlaybackFormat.Channels;
                _presentation.Append(frames, Capture(before));
                return frames;
            }
            finally { Volatile.Write(ref _published, before); }
        }
        finally { Volatile.Write(ref _renderOwner, 0); }
    }

    public void Dispose()
    {
        while (true)
        {
            var before = WaitForIdle();
            if (before.Disposed) return;
            var empty = new Publication(Enumerable.Range(0, 4).Select(_ => new Slot(null, 0, 0, 1, .75f, false)).ToArray(), true);
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _published, empty, before), before)) continue;
            foreach (var slot in before.Slots) slot.Voice?.Dispose();
            return;
        }
    }

    private sealed class Voice : IDisposable
    {
        internal readonly CachedTrack Track;
        internal readonly DeckCursor Cursor;
        private readonly CachedPcmSource _source;
        private readonly StreamingTempoAudio _tempo = new();
        private bool _streaming;
        private double _rate = 1;
        private float _gain;
        internal int AppliedSeek = -1;
        internal double ActualRate => Volatile.Read(ref _rate);

        internal Voice(CachedTrack track, long cue)
        {
            Track = track;
            Cursor = new(track.Waveform.TotalFrames, cue);
            _source = new(track.Path, Cursor);
        }

        internal int Read(Slot slot, Span<float> target)
        {
            if (AppliedSeek != slot.SeekVersion)
            {
                _streaming = Math.Abs(slot.Rate - 1) > .000001;
                if (_streaming) _tempo.Begin(_source, slot.Cue, slot.Rate);
                else _source.Reposition(slot.Cue);
                Volatile.Write(ref _rate, slot.Rate);
                Volatile.Write(ref AppliedSeek, slot.SeekVersion);
            }
            else if (!_streaming && Math.Abs(slot.Rate - 1) > .000001)
            {
                _tempo.Begin(_source, Cursor.Position, slot.Rate);
                _streaming = true;
            }
            if (_streaming)
            {
                int read = _tempo.Read(_source, Cursor, target, slot.Rate);
                Volatile.Write(ref _rate, _tempo.Speed);
                return read;
            }
            return _source.ReadAtRate(target, 1);
        }

        internal void AddTo(Span<float> master, ReadOnlySpan<float> input, float gain)
        {
            // Ramp gain changes at sample rate, preserving the stereo balance.
            const float step = 1f / 240;
            for (int n = 0; n < master.Length; n += 2)
            {
                _gain += Math.Clamp(gain - _gain, -step, step);
                master[n] += input[n] * _gain;
                master[n + 1] += input[n + 1] * _gain;
            }
        }

        public void Dispose() => _source.Dispose();
    }
}
