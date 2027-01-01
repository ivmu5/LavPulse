using Laveyana.Audio.Playback.Telemetry;
using Laveyana.Audio.Processing.Transitions;
using Laveyana.Audio.Processing.Equalizer;
using Laveyana.Audio;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static async Task CheckPauseAndResume(CachedTrack first, CachedTrack second, bool duringMix)
    {
        using var session = new QueuePlaybackSession();
        session.SetFirst(first);
        session.SetAutoMix(false);
        if (duringMix)
        {
            Require(session.SetNext(second) && session.RequestMix(), "The crossfade could not start.");
            Require(session.Snapshot is { MixPending: true, IsMixing: true, Incoming: null }, "The pending mix was not exposed.");
            Require(!session.Seek(first, Rate) && !session.TrySetSpeed(first, 1.25), "The pending mix allowed edits to the outgoing deck.");
        }

        var block = new float[BlockSize * PlaybackFormat.Channels];
        int rendered = 0;
        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == BlockSize, "Initial PCM block is missing.");
            if (duringMix)
            {
                Require(session.Snapshot is { MixPending: false, IsMixing: true, Incoming: not null }, "The active mix was not exposed.");
                Require(!session.Seek(first, Rate) && !session.Seek(second, Rate) && !session.TrySetSpeed(first, 1.25),
                    "The active mix allowed edits to a deck.");
            }
            Require(session.RequestPause(), "The fade request was not accepted.");
            Require(!session.RequestPause(), "A duplicate request restarted the fade.");

            int frames;
            float previousGain = 1;
            while ((frames = source.Render(block)) > 0)
            {
                for (int frame = 0; frame < frames; frame++)
                {
                    int index = frame * PlaybackFormat.Channels;
                    float left = block[index] * 4;
                    float right = block[index + 1] * 4;
                    float gain = MathF.Sqrt(left * left + right * right);
                    Require(float.IsFinite(gain) && gain <= previousGain + .00001f, "The output gain increased during the fade.");
                    float expected = HyperbolicFade.Gains((float)rendered / (PauseFrames - 1)).Outgoing;
                    Require(Math.Abs(expected - gain) < .00001f, "The output did not follow the expected hyperbolic curve.");
                    if (rendered == PauseFrames - 1)
                    {
                        Require(left == 0 && right == 0, "The final frame was not silent.");
                    }
                    previousGain = gain;
                    rendered++;
                }
            }
            Require(source.Render(block) == 0, "The output continued after the fade.");
        }), startMilliseconds: 0, CancellationToken.None);

        long pausedAt = BlockSize + PauseFrames;
        Require(rendered == PauseFrames, "The fade length was not 300 ms.");
        Require(session.Snapshot.Current?.Position == pausedAt, "The outgoing cursor did not stop at the last faded frame.");
        if (duringMix)
        {
            Require(session.Snapshot.Incoming?.Position == pausedAt, "The incoming deck did not pause with the outgoing deck.");
        }

        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == BlockSize, "The next output run inherited the paused state.");
            Require(block[0] == 0 && block[block.Length - 2] > 0, "Resume did not start with a fade.");
        }), CancellationToken.None);
        Require(session.Snapshot.Current?.Position == pausedAt + BlockSize, "Resume did not continue from the saved cursor.");
        if (duringMix)
        {
            Require(session.Snapshot.Incoming?.Position == pausedAt + BlockSize, "The paused crossfade did not resume.");
        }
    }

    /// <summary>Playback-head measurements must gate both deck and spectrum presentation.</summary>
    private static void CheckAudioPresentationHistory(CachedTrack first, CachedTrack second)
    {
        var start = new QueueSnapshot(new PlayingTrack(first, 0, Deck.A), null);
        var timeline = new AudioPresentationHistory<QueueSnapshot>(start);
        timeline.Append(Rate / 10, new QueueSnapshot(new PlayingTrack(first, Rate / 10, Deck.A), null));
        timeline.Append(Rate / 10, new QueueSnapshot(new PlayingTrack(second, Rate / 10, Deck.B), null));
        Require(timeline.Read().Current?.Track == second,
            "A backend without a playback counter must use the last rendered state.");
        timeline.ReportOutputPosition(0);
        Require(timeline.Read().Current?.Position == 0 && timeline.PresentedFrame == 0,
            "The playhead moved before the output began playing.");
        timeline.ReportOutputPosition(Rate / 10);
        Require(timeline.Read().Current?.Track == first && timeline.PresentedFrame == Rate / 10,
            "The deck jumped to a successor still buffered by the device.");
        timeline.ReportOutputPosition(Rate / 5);
        Require(timeline.Read().Current?.Track == second,
            "The deck failed to advance after the output actually reached the next track.");
        timeline.SetDelay(Rate / 10);
        Require(timeline.Read().Current?.Track == first && timeline.PresentedFrame == Rate / 10,
            "Optional Bluetooth latency compensation did not delay the visual timeline.");
        timeline.SetDelay(0);
        Require(timeline.Read().Current?.Track == second,
            "Resetting visual compensation did not restore the latest audible deck.");
        var wrapped = new AudioPresentationHistory<QueueSnapshot>(start);
        for (int block = 1; block <= 750; block++)
            wrapped.Append(100, new QueueSnapshot(new PlayingTrack(first, block * 100, Deck.A), null));
        foreach (long frame in new long[] { 0, 23900, 24001, 36099, 70000, 74999, 75000, 80000 })
        {
            wrapped.ReportOutputPosition(frame);
            long expected = Math.Clamp(frame / 100 * 100, 23900, 75000);
            Require(wrapped.Read().Current?.Position == expected,
                "The wrapped presentation ring did not return the preceding snapshot.");
        }
        Console.WriteLine("OK: device-head synchronized deck states, wrapped history and optional Bluetooth latency compensation.");
    }

    private static void CheckAcceptedRhythmPublication(CachedTrack first, CachedTrack second)
    {
        long[] machineBeats = [0, 24000, 48000, 72000, 96000, 120000];
        var machine = new TrackBeatGrid(120, 0, .8f, [.. machineBeats])
        {
            BeatFrames = machineBeats,
            Sections = [new(0, 144000, 120, .8f, 6, 6)]
        };
        var baseline = new CachedTrack(first.Name, first.Path, first.Waveform with { Rhythm = machine });
        var track = new CachedTrack(first.Name, first.Path, baseline.Waveform);
        long[] candidateBeats = [1000, 25000, 49000, 73000, 97000, 121000];
        var candidate = new TrackBeatGrid(120, 1000, .9f, [.. machineBeats])
        {
            BeatFrames = candidateBeats,
            // A local correction may clip inherited sections to 1–3 beats.
            Sections = [new(0, 72000, 120, .8f, 3, 3), new(72000, 144000, 120, .9f, 3, 3)]
        };

        Require(ReferenceEquals(track.EffectiveRhythm, machine) && track.AcceptedRhythm is null &&
            track.CanUseAcceptedRhythm(candidate) && track.AcceptedRhythm is null,
            "Validating a prospective grid changed active rhythm or rejected clipped fragments.");
        Require(track.TrySetAcceptedRhythm(candidate), "Could not publish the explicitly accepted rhythm.");
        var snapshot = track.AcceptedRhythm!;
        Require(ReferenceEquals(track.EffectiveRhythm, snapshot) && !ReferenceEquals(snapshot, candidate) &&
            ReferenceEquals(track.Waveform.Rhythm, machine) && snapshot.BeatFrames.SequenceEqual(candidateBeats),
            "Acceptance replaced the source analysis or did not publish the full snapshot.");

        candidate.BeatFrames[0] = -1;
        candidate.TransientFrames[0] = -1;
        candidate.Sections[0] = candidate.Sections[0] with { EndFrame = 0 };
        Require(snapshot.BeatFrames[0] == 1000 && snapshot.TransientFrames[0] == 0 &&
            snapshot.Sections[0].EndFrame == 72000 && !track.TrySetAcceptedRhythm(candidate) &&
            ReferenceEquals(track.EffectiveRhythm, snapshot),
            "Editing/rejecting a candidate corrupted the accepted timing.");

        foreach (var invalid in new[]
        {
            snapshot with { BeatFrames = null! },
            snapshot with { BeatFrames = [1000, 25000, 25000, 73000, 97000, 121000] },
            snapshot with { BeatFrames = [1000, 25000, 49000, 73000, 97000, track.Waveform.TotalFrames] },
            snapshot with { Sections = [snapshot.Sections[0], snapshot.Sections[1] with { StartFrame = 71000 }] },
            snapshot with { Sections = [snapshot.Sections[0] with { MatchedBeats = 4 }, snapshot.Sections[1]] },
            snapshot with { Sections = [snapshot.Sections[0] with { Confidence = float.NaN }, snapshot.Sections[1]] }
        })
            Require(!track.CanUseAcceptedRhythm(invalid) && !track.TrySetAcceptedRhythm(invalid) &&
                ReferenceEquals(track.EffectiveRhythm, snapshot), "Invalid overlay replaced the active grid.");

        // Readers observe a single published reference, never a partially
        // edited grid, even while the control path accepts or clears a grid.
        Parallel.Invoke(() =>
        {
            for (int i = 0; i < 128; i++)
            {
                Require(track.TrySetAcceptedRhythm(null) && track.TrySetAcceptedRhythm(snapshot),
                    "Concurrent accepted-grid publication failed.");
            }
        },
        () =>
        {
            for (int i = 0; i < 1024; i++)
            {
                var rhythm = track.EffectiveRhythm!;
                Require(rhythm.BeatFrames.Length == 6 &&
                    (rhythm.FirstBeatFrame == 0 && rhythm.BeatFrames[0] == 0 ||
                     rhythm.FirstBeatFrame == 1000 && rhythm.BeatFrames[0] == 1000),
                    "An active reader observed an incomplete rhythm snapshot.");
            }
        });

        using (var queue = new QueueSource())
        {
            queue.SetAutoMix(false);
            queue.SetFirst(track);
            var pcm = new float[BlockSize * PlaybackFormat.Channels];
            Require(queue.Read(pcm) == BlockSize, "Accepted grid interrupted PCM reading.");
            Require(track.TrySetAcceptedRhythm(null) && ReferenceEquals(track.EffectiveRhythm, machine) &&
                queue.Read(pcm) == BlockSize && queue.Snapshot.Current?.Position == 2 * BlockSize,
                "Clearing accepted rhythm rewound or interrupted playback.");
            Require(track.TrySetAcceptedRhythm(snapshot), "Could not restore the accepted grid.");
            long requestedFrame = Rate / 2 + 17;
            Require(queue.TrySeek(track, requestedFrame) && queue.Read(pcm) == BlockSize &&
                queue.Snapshot.Current?.Position == requestedFrame + BlockSize,
                "Exact seek changed to an implicit quantized seek.");
        }

        // No beat-matching transport exists yet. The safe fallback must
        // keep the existing automatic crossfade and PCM exactly unchanged.
        using (var normal = new QueueSource())
        using (var corrected = new QueueSource())
        {
            normal.SetFirst(baseline);
            corrected.SetFirst(track);
            normal.SetCrossfadeDuration(100);
            corrected.SetCrossfadeDuration(100);
            Require(normal.SetNext(second) && corrected.SetNext(second), "Cannot stage the fallback crossfade.");
            long frame = track.Waveform.TotalFrames - 2 * BlockSize;
            Require(normal.TrySeek(baseline, frame) && corrected.TrySeek(track, frame),
                "Cannot stage the fallback crossfade near the end.");
            var left = new float[BlockSize * PlaybackFormat.Channels];
            var right = new float[left.Length];
            for (int i = 0; i < 4; i++)
            {
                Require(normal.Read(left) == BlockSize && corrected.Read(right) == BlockSize &&
                    left.SequenceEqual(right) &&
                    normal.Snapshot.Current?.Position == corrected.Snapshot.Current?.Position &&
                    normal.Snapshot.Incoming?.Position == corrected.Snapshot.Incoming?.Position,
                    "An accepted grid changed the existing time-based crossfade fallback.");
            }
            Require(normal.Snapshot.Current?.Track == second && corrected.Snapshot.Current?.Track == second,
                "The fallback crossfade did not complete.");
        }

        var withoutMachine = new CachedTrack(first.Name, first.Path, first.Waveform with { Rhythm = null });
        Require(withoutMachine.EffectiveRhythm is null && withoutMachine.TrySetAcceptedRhythm(snapshot) &&
            withoutMachine.EffectiveRhythm is not null && withoutMachine.TrySetAcceptedRhythm(null) &&
            withoutMachine.EffectiveRhythm is null, "Missing machine rhythm did not fall back safely.");
        Console.WriteLine("OK: explicit rhythm acceptance, isolated snapshots, exact seek and time-based crossfade fallback.");
    }

    private static TrackBeatGrid MixTestRhythm(long total, int phase, int period = 24000, float confidence = .9f)
    {
        long[] beats = Enumerable.Range(0, (int)((total - 1 - phase) / period + 1))
            .Select(i => phase + (long)i * period).ToArray();
        double bpm = 60d * Rate / period;
        return new TrackBeatGrid(bpm, beats[0], confidence, [.. beats])
        {
            BeatFrames = beats,
            Sections = [new(0, total, bpm, confidence, beats.Length, beats.Length)]
        };
    }

    private static void CheckIntelligentAutoMix(CachedTrack first, CachedTrack second)
    {
        const int fadeMs = 2500, maximum = Rate * fadeMs / 1000;
        long end = first.Waveform.TotalFrames, nominal = end - maximum;
        var outgoing = new CachedTrack(first.Name, first.Path, first.Waveform with
        { Rhythm = MixTestRhythm(end, 6000) });
        var incoming = new CachedTrack(second.Name, second.Path, second.Waveform with
        { Rhythm = MixTestRhythm(second.Waveform.TotalFrames, 0) });

        IntelligentAutoMixPlan? Plan(CachedTrack a, CachedTrack b, int frames = maximum) =>
            IntelligentAutoMixPlanner.Plan(a, b, a.EffectiveRhythm, b.EffectiveRhythm, frames);

        void Rejected(CachedTrack a, CachedTrack b, IntelligentAutoMixStartReason expected, int frames = maximum)
        {
            Require(IntelligentAutoMixPlanner.Plan(a, b, a.EffectiveRhythm, b.EffectiveRhythm, frames,
                    out var reason) is null && reason == expected,
                $"Expected planning rejection {expected}, got {reason}.");
        }

        var plan = Plan(outgoing, incoming);
        Require(plan is { MatchedBeats: >= 4, MeanPhaseErrorFrames: 0 } && plan.FadeFrames == maximum - 6000,
            "A supported phase-aligned tail did not get the longest aligned fade.");
        long plannedStart = end - plan!.FadeFrames;
        Require(plan.Preview is { } preview && ReferenceEquals(preview.Outgoing, outgoing) &&
            ReferenceEquals(preview.Incoming, incoming) && preview.SelectedStartFrame == plannedStart &&
            preview.EndFrame == end && preview.CandidateStartFrames.SequenceEqual(new[] { plannedStart, plannedStart + 24000 }),
            "The preview did not expose exactly the production planner's two eligible starts.");

        CachedTrack Regrid(CachedTrack track, TrackBeatGrid? grid) =>
            new(track.Name, track.Path, track.Waveform with { Rhythm = grid });
        Require(Plan(Regrid(outgoing, null), incoming) is null && Plan(outgoing, Regrid(incoming, null)) is null &&
            Plan(outgoing, incoming, 0) is null &&
            Plan(Regrid(outgoing, MixTestRhythm(end, 6000, confidence: .2f)), incoming) is null &&
            Plan(outgoing, Regrid(incoming, MixTestRhythm(end, 0, 22000))) is null &&
            Plan(outgoing, Regrid(incoming, MixTestRhythm(end, 0, 12000))) is null &&
            Plan(outgoing, Regrid(incoming, MixTestRhythm(end, 72000))) is null,
            "Missing/weak rhythm, distant intro, incompatible or octave-only tempo did not fall back.");
        Rejected(outgoing, incoming, IntelligentAutoMixStartReason.UnsupportedOverlap, 0);
        Rejected(Regrid(outgoing, null), incoming, IntelligentAutoMixStartReason.MissingOrInvalidGrid);
        Rejected(Regrid(outgoing, MixTestRhythm(end, 6000, confidence: .2f)), incoming,
            IntelligentAutoMixStartReason.WeakLocalRhythm);
        Rejected(outgoing, Regrid(incoming, MixTestRhythm(end, 0, 22000)),
            IntelligentAutoMixStartReason.IncompatibleTempo);
        Rejected(outgoing, Regrid(incoming, MixTestRhythm(end, 72000)), IntelligentAutoMixStartReason.DistantIntro);

        var clipped = outgoing.EffectiveRhythm!;
        long boundary = clipped.BeatFrames[^3];
        int leftCount = clipped.BeatFrames.Length - 3;
        clipped = clipped with { Sections = [
            new(0, boundary, 120, .9f, leftCount, leftCount),
            new(boundary, end, 120, .9f, 3, 3)] };
        Require(Plan(Regrid(outgoing, clipped), incoming) is null,
            "A clipped or split region was promoted into an independently supported mix anchor.");

        var keyA = new TrackMusicalKey(9, MusicalMode.Minor, .8f, .9f, .2f, 8, 10);
        var keyB = new TrackMusicalKey(1, MusicalMode.Minor, .8f, .9f, .2f, 8, 10);
        var tonalA = new CachedTrack(outgoing.Name, outgoing.Path, outgoing.Waveform with { MusicalKey = keyA });
        var tonalB = new CachedTrack(incoming.Name, incoming.Path, incoming.Waveform with { MusicalKey = keyB });
        Require(Plan(tonalA, tonalB) is null, "A known harmonic clash was accepted.");
        Rejected(tonalA, tonalB, IntelligentAutoMixStartReason.HarmonyClash);

        // Drive actual queue PCM to the first overlapping block, including
        // a non-block-aligned boundary. Incoming source must start at zero.
        QueueSource Stage(CachedTrack a, CachedTrack b, bool enable)
        {
            var queue = new QueueSource();
            queue.SetFirst(a);
            queue.SetCrossfadeDuration(fadeMs);
            Require(queue.SetNext(b), "Cannot stage successor.");
            queue.SetIntelligentAutoMix(enable);
            queue.SetIntelligentAutoMixTraceEnabled(true);
            return queue;
        }

        long Start(QueueSource queue, CachedTrack track, long frame, bool manual = false)
        {
            Require(queue.TrySeek(track, frame), "Cannot seek to the transition test region.");
            if (manual) Require(queue.RequestMix(), "Manual mix was rejected.");
            var samples = new float[BlockSize * PlaybackFormat.Channels];
            for (int i = 0; i < 120; i++)
            {
                Require(queue.Read(samples) == BlockSize, "PCM gap while approaching the transition.");
                var snapshot = queue.Snapshot;
                if (snapshot.Current is { } current && snapshot.Incoming is { } next)
                    return current.Position - next.Position;
            }
            throw new InvalidOperationException("The transition did not begin.");
        }

        IntelligentAutoMixStart Observed(QueueSource queue, IntelligentAutoMixStartReason reason)
        {
            var evidence = queue.CaptureIntelligentAutoMixDiagnostics();
            Require(evidence.AlignedStarted + evidence.FallbackStarted == 1 &&
                evidence.Reasons.Sum(item => item.Count) == 1 &&
                evidence.Reasons.Single(item => item.Reason == reason).Count == 1 &&
                evidence.TraceCount == 1 && evidence.RecentStarts.Length == 1 &&
                evidence.RecentStarts[0].Reason == reason,
                $"The actual transition was not attributed to {reason} exactly once.");
            return evidence.RecentStarts[0];
        }

        using (var ordinary = Stage(outgoing, incoming, false))
            Require(ordinary.MixPreview is null && Start(ordinary, outgoing, nominal) == nominal &&
                ordinary.IntelligentAutoMixCounts == (0L, 0L),
                "The default time fade changed, showed a preview or was counted as an intelligent attempt.");
        using (var visible = Stage(outgoing, incoming, true))
        {
            var prepared = visible.MixPreview;
            Require(prepared is not null && ReferenceEquals(prepared, visible.MixPreview),
                "Preview polling did not reuse the prepared immutable geometry.");
            visible.SetAutoMix(false);
            Require(visible.MixPreview is null, "Automix off left a preview.");
            visible.SetAutoMix(true);
            visible.SetRepeatOne(true);
            Require(visible.MixPreview is null, "Repeat-one left a preview.");
            visible.SetRepeatOne(false);
            visible.SetQueueEnabled(false);
            Require(visible.MixPreview is null, "Disabled queue left a preview.");
            visible.SetQueueEnabled(true);
            Require(visible.TrySetSpeed(outgoing, 1.05) && visible.MixPreview is null &&
                visible.TrySetSpeed(outgoing, 1) && ReferenceEquals(prepared, visible.MixPreview),
                "Speed changes did not gate the preview.");
            Require(visible.TrySeek(outgoing, plannedStart + 1) && visible.MixPreview is null &&
                visible.TrySeek(outgoing, 0) && ReferenceEquals(prepared, visible.MixPreview),
                "Pending seeks did not gate the selected boundary.");
            visible.SetCrossfadeDuration(0);
            Require(visible.MixPreview is null, "Zero overlap left a preview.");
            visible.SetCrossfadeDuration(fadeMs);
            Require(visible.MixPreview is not null, "Restored overlap did not replan.");
            Require(visible.SetNext(Regrid(incoming, null)) && visible.MixPreview is null &&
                visible.SetNext(incoming) && visible.MixPreview is { } restored &&
                ReferenceEquals(restored.Incoming, incoming), "Successor changes left stale preview geometry.");
            Require(visible.SetNext(null) && visible.MixPreview is null && visible.SetNext(incoming) &&
                visible.RequestMix() && visible.MixPreview is null, "Queue clearing or manual mixing left a preview.");
        }
        using (var intelligent = Stage(outgoing, incoming, true))
        {
            intelligent.RefreshIntelligentAutoMixPlan();
            Require(intelligent.IntelligentAutoMixCounts == (0L, 0L) &&
                intelligent.CaptureIntelligentAutoMixDiagnostics().TraceCount == 0,
                "Planning or replanning was counted as an actual transition.");
            Require(Start(intelligent, outgoing, nominal) == plannedStart &&
                intelligent.IntelligentAutoMixCounts == (1L, 0L) && intelligent.MixPreview is null,
                "The PCM render path ignored the precomputed phase boundary.");
            var evidence = Observed(intelligent, IntelligentAutoMixStartReason.Aligned);
            Require(evidence is { PlannedMatchedBeats: >= 4, PlannedMeanPhaseErrorFrames: 0,
                    PlannedMaximumPhaseErrorFrames: 0, PlannedOutgoingBpm: 120, PlannedIncomingBpm: 120,
                    IncomingStartFrame: 0, PlannedOutgoingAccepted: false, PlannedIncomingAccepted: false } &&
                evidence.ActualFadeFrames == plan.FadeFrames && evidence.OutgoingStartFrame == plannedStart &&
                evidence.OutgoingTotalFrames == end && evidence.ConfiguredFadeFrames == maximum,
                "Trace does not describe the exact executed aligned boundary and stored plan.");
            // Settings changes during a running fade must preserve its cursors
            // and length; finish exactly at the original track end.
            intelligent.SetIntelligentAutoMix(false);
            intelligent.SetCrossfadeDuration(0);
            var samples = new float[BlockSize * PlaybackFormat.Channels];
            while (intelligent.Snapshot.Current?.Track == outgoing)
            {
                int frames = (int)Math.Min(BlockSize, end - intelligent.Snapshot.Current!.Value.Position);
                Require(frames > 0 && intelligent.Read(samples.AsSpan(0, frames * PlaybackFormat.Channels)) == frames,
                    "The live setting change broke the running crossfade.");
            }
            Require(intelligent.Snapshot.Current is { } current && current.Track == incoming &&
                current.Position == plan.FadeFrames && intelligent.MixPreview is null,
                "Adaptive fade dropped outgoing tail, skipped incoming PCM or retained the previous preview.");
        }
        using (var manual = Stage(outgoing, incoming, true))
            Require(Start(manual, outgoing, nominal - 1000, manual: true) == nominal - 1000 &&
                manual.IntelligentAutoMixCounts == (0L, 0L),
                "Intelligent automix changed an explicit manual mix.");
        using (var missing = Stage(Regrid(outgoing, null), incoming, true))
        {
            var machineMissing = missing.Snapshot.Current!.Value.Track;
            Require(Start(missing, machineMissing, nominal) == nominal,
                "Missing rhythm did not retain the legacy transition.");
            var evidence = Observed(missing, IntelligentAutoMixStartReason.MissingOrInvalidGrid);
            Require(evidence.PlannedFadeFrames is null && evidence.ActualFadeFrames == maximum,
                "A planner rejection leaked invented aligned metrics.");
        }
        using (var speed = Stage(outgoing, incoming, true))
        {
            Require(speed.TrySetSpeed(outgoing, 1.05), "Cannot stage changed playback speed.");
            Start(speed, outgoing, nominal);
            Require(Observed(speed, IntelligentAutoMixStartReason.SpeedChanged).Speed == 1.05,
                "Changed speed did not explain the legacy fallback.");
        }
        using (var disabled = Stage(outgoing, incoming, true))
        {
            disabled.SetAutoMix(false);
            Require(disabled.TrySeek(outgoing, nominal), "Cannot stage disabled automation.");
            var samples = new float[BlockSize * PlaybackFormat.Channels];
            Require(disabled.Read(samples) == BlockSize && !disabled.Snapshot.IsMixing,
                "Intelligent option bypassed the ordinary automix switch.");
        }
        // A live edit invalidates the plan until the control path replans the
        // exact accepted snapshots. The renderer must not run analysis.
        using (var stale = Stage(outgoing, incoming, true))
        {
            Require(outgoing.TrySetAcceptedRhythm(MixTestRhythm(end, 12000, confidence: .40f)) && !plan.IsCurrent(outgoing, incoming),
                "Accepted rhythm did not invalidate the original plan.");
            Require(stale.MixPreview is null && Start(stale, outgoing, nominal) == nominal && stale.IntelligentAutoMixCounts == (0L, 1L),
                "A stale plan affected playback after the accepted grid changed.");
            var evidence = Observed(stale, IntelligentAutoMixStartReason.RhythmChanged);
            Require(evidence.PlannedFadeFrames == plan.FadeFrames && evidence.ActualFadeFrames == maximum,
                "Stale plan evidence was confused with the actual fallback length.");
        }
        var revised = Plan(outgoing, incoming);
        Require(revised is not null && revised.FadeFrames == maximum - 12000, "The accepted rhythm was not used for planning.");
        using (var refreshed = Stage(outgoing, incoming, false))
        {
            refreshed.SetIntelligentAutoMix(true);
            Require(outgoing.TrySetAcceptedRhythm(null), "Could not reset accepted rhythm.");
            Require(refreshed.MixPreview is null, "Reset grid left an old preview before explicit refresh.");
            refreshed.RefreshIntelligentAutoMixPlan();
            Require(refreshed.MixPreview?.SelectedStartFrame == plannedStart, "Refreshed preview ignored the machine grid.");
            Require(Start(refreshed, outgoing, nominal) == plannedStart, "Explicit refresh ignored the reset source grid.");
            Require(Observed(refreshed, IntelligentAutoMixStartReason.Aligned).PlannedOutgoingAccepted == false,
                "Reset acceptance left stale provenance in the transition evidence.");
        }
        using (var missed = Stage(outgoing, incoming, true))
        {
            Require(Start(missed, outgoing, plannedStart + 123) == plannedStart + 123 &&
                missed.IntelligentAutoMixCounts == (0L, 1L),
                "A seek past the boundary caused a rewind or delayed ordinary fallback.");
            Require(!Observed(missed, IntelligentAutoMixStartReason.MissedBoundary).WaitedForAlignedSuccessor,
                "An explicit seek was misreported as successor readiness.");
        }
        CheckIntelligentTraceRetention(plan!);
        CheckCenteredPhaseResearch();
        Console.WriteLine("OK: opt-in phase-aligned automix, default/manual/unsafe fallback, live edits and exact PCM continuity.");
    }

    private static void CheckIntelligentTraceRetention(IntelligentAutoMixPlan plan)
    {
        var trace = new IntelligentAutoMixTrace();
        RecordMany(trace, plan, 1);
        Require(trace.ReadSnapshot() is { TraceCount: 0, RecentStarts.Length: 0, AlignedStarted: 1 },
            "Disabled detailed tracing should retain only cumulative operational counts.");
        trace.SetTraceEnabled(true);
        const int iterations = 100_000;
        RecordMany(trace, plan, iterations);
        long bytes = RecordMany(trace, plan, iterations);
        Require(bytes == 0, $"Render-side automix trace writes allocated {bytes} managed bytes.");

        Parallel.Invoke(() => RecordMany(trace, plan, iterations), () =>
        {
            for (int i = 0; i < 1000; i++) CheckSnapshot(trace.ReadSnapshot());
        });
        var snapshot = trace.ReadSnapshot();
        CheckSnapshot(snapshot);
        Require(snapshot.TraceCount == iterations * 3 && snapshot.RecentStarts.Length == IntelligentAutoMixTrace.HistoryCapacity &&
            snapshot.RecentStarts[0].TraceSequence == snapshot.TraceCount - IntelligentAutoMixTrace.HistoryCapacity + 1,
            "Trace history was not bounded or overwrote the wrong entries.");

        trace.SetTraceEnabled(false);
        RecordMany(trace, plan, 1);
        Require(trace.ReadSnapshot() is { } off && off.TraceCount == snapshot.TraceCount &&
            off.AlignedStarted == snapshot.AlignedStarted + 1,
            "Disabled tracing appended events or stopped the cumulative counter.");
        trace.ClearTrace();
        Require(trace.ReadSnapshot() is { RecentStarts.Length: 0 } cleared &&
            cleared.TraceClearedThrough == cleared.TraceCount && cleared.AlignedStarted == snapshot.AlignedStarted + 1,
            "Clearing detailed evidence exposed obsolete events or reset operational counters.");
        trace.SetTraceEnabled(true);
        RecordMany(trace, plan, 1);
        Require(trace.ReadSnapshot() is { RecentStarts.Length: 1 } resumed &&
            resumed.RecentStarts[0].TraceSequence == resumed.TraceClearedThrough + 1,
            "A cleared trace did not restart from its watermark.");
        // A delayed completion must not modify a cleared or overwritten row.
        long pending = trace.Record(IntelligentAutoMixStartReason.Aligned, plan.FadeFrames, plan.FadeFrames,
            plan.FadeFrames * 2, plan.FadeFrames, 0, 1, false, plan, false, false);
        trace.SetTraceEnabled(false);
        trace.RecordCompletion(pending, 17, 1);
        Require(!trace.ReadSnapshot().RecentStarts[^1].CompletionObserved,
            "Completion updated a disabled trace.");
        trace.ClearTrace();
        trace.SetTraceEnabled(true);
        trace.RecordCompletion(pending, 17, 1);
        Require(trace.ReadSnapshot().RecentStarts.Length == 0, "A cleared trace reappeared at completion.");
        long overwrittenSequence = trace.ReadSnapshot().TraceCount + 1;
        RecordMany(trace, plan, IntelligentAutoMixTrace.HistoryCapacity + 1);
        var retained = trace.ReadSnapshot();
        trace.RecordCompletion(overwrittenSequence, 17, 1);
        trace.RecordCompletion(retained.RecentStarts[^1].TraceSequence, 17, 1);
        Require(trace.ReadSnapshot().RecentStarts.SequenceEqual(retained.RecentStarts),
            "An overwritten or already completed row was mutated.");
        Console.WriteLine($"OK: coherent bounded automix diagnostics, {iterations} warm start/completion pairs allocated {bytes} bytes.");

        static void CheckSnapshot(IntelligentAutoMixDiagnostics evidence)
        {
            Require(evidence.Reasons.Sum(item => item.Count) == evidence.AlignedStarted + evidence.FallbackStarted &&
                evidence.RecentStarts.Length <= IntelligentAutoMixTrace.HistoryCapacity,
                "Concurrent reader observed inconsistent diagnostic totals.");
            for (int i = 0; i < evidence.RecentStarts.Length; i++)
            {
                var item = evidence.RecentStarts[i];
                Require(item.TraceSequence == evidence.TraceCount - evidence.RecentStarts.Length + i + 1 &&
                    item.StartSequence == item.TraceSequence + 1 &&
                    item.Reason is IntelligentAutoMixStartReason.Aligned or IntelligentAutoMixStartReason.MissedBoundary &&
                    item.PlannedFadeFrames.HasValue &&
                    item.CompletedReplacedFrames.HasValue == item.CompletedStarvedReads.HasValue &&
                    (!item.CompletionObserved ||
                        item.CompletedReplacedFrames == (item.Reason == IntelligentAutoMixStartReason.Aligned ? 0 : BlockSize) &&
                        item.CompletedStarvedReads == (item.Reason == IntelligentAutoMixStartReason.Aligned ? 0 : 1)),
                    "Concurrent reader observed a torn trace entry.");
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static long RecordMany(IntelligentAutoMixTrace trace, IntelligentAutoMixPlan plan, int count)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++)
            {
                bool aligned = i % 2 == 0;
                long sequence = trace.Record(aligned ? IntelligentAutoMixStartReason.Aligned : IntelligentAutoMixStartReason.MissedBoundary,
                    plan.FadeFrames, plan.FadeFrames, plan.FadeFrames * 2, plan.FadeFrames, 0, 1, false, plan, false, false);
                trace.RecordCompletion(sequence, aligned ? 0 : BlockSize, aligned ? 0 : 1);
            }
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static async Task CheckAudibleQueueSnapshot(CachedTrack first, CachedTrack second)
    {
        CheckAcceptedRhythmPublication(first, second);
        CheckIntelligentAutoMix(first, second);
        using var session = new QueuePlaybackSession();
        session.SetFirst(first);
        session.SetAutoMix(false);
        session.SetCrossfadeDuration(0);
        Require(session.SetNext(second), "Cannot queue a track for presentation test.");
        var block = new float[BlockSize * PlaybackFormat.Channels];
        await session.RunAsync(new InMemoryOutput(source =>
        {
            source.ReportOutputPosition(0);
            Require(source.Render(block) == BlockSize && session.Snapshot.Current?.Position == BlockSize,
                "Playback did not render ahead of the hardware clock.");
            Require(session.PresentedSnapshot.Current?.Position == 0,
                "Rendered PCM advanced the deck before the speaker consumed it.");
            source.ReportOutputPosition(BlockSize);
            Require(session.PresentedSnapshot.Current?.Position == BlockSize,
                "Presented deck did not follow the native playback head.");
            session.SetVisualDelay((int)Math.Round(BlockSize * 1000d / Rate));
            Require(session.PresentedSnapshot.Current?.Position == 0,
                "Queue presentation did not follow the changed latency setting.");
            session.SetVisualDelay(0);
            session.SetVisualDelayGradually(100);
            Require(session.EffectiveVisualDelayMilliseconds == 0 &&
                session.PresentedSnapshot.Current?.Position == BlockSize,
                "Live compensation target rewound the presented deck.");
            session.SetVisualDelayGradually(0);
            Require(session.RequestMix() && source.Render(block) == BlockSize && session.Snapshot.Current?.Track == second,
                "Audio did not complete the immediate track transition.");
            Require(session.PresentedSnapshot.Current?.Track == first,
                "Visual presentation changed tracks while the successor was only buffered.");
            source.ReportOutputPosition(2 * BlockSize);
            Require(session.PresentedSnapshot.Current?.Track == second,
                "Visual deck did not change after the output reached the next block.");
        }), 0, CancellationToken.None);
    }

    private static void CheckShortTrack()
    {
        var output = new TransportFadeSource(new ShortSource(), startMilliseconds: 0);
        Span<float> block = stackalloc float[PlaybackFormat.Channels * 10];
        Require(output.RequestPause(300) && output.Read(block) == 4, "Could not render the short tail.");
        Require(block[0] == 1 && block[6] == 0 && output.Read(block) == 0, "The short tail did not fade to zero.");
        var malformed=new InvalidFrameSource();
        var invalidFade=new TransportFadeSource(malformed,100);
        try { invalidFade.Read(block);throw new InvalidOperationException("Invalid transport frame count accepted."); }
        catch(InvalidDataException) { }
        var invalidEq=new MasterEqualizerSource(malformed);
        try { invalidEq.Read(block);throw new InvalidOperationException("Invalid equalizer frame count accepted."); }
        catch(InvalidDataException) { }
    }

    private sealed class InvalidFrameSource : Laveyana.Audio.IPcmSource
    {
        public int SampleRate=>48000;
        public int Read(Span<float> destination)=>destination.Length/2+1;
    }

    private static async Task CheckStartupAndRate(CachedTrack first, CachedTrack second)
    {
        using var session = new QueuePlaybackSession();
        session.SetFirst(first);
        session.SetCrossfadeDuration(0);
        Require(session.TrySetSpeed(first, 1.25), "Could not set outgoing rate.");
        Require(session.SetNext(second), "Could not queue incoming track.");

        var block = new float[BlockSize * PlaybackFormat.Channels];
        int rendered = 0;
        await session.RunAsync(new InMemoryOutput(source =>
        {
            while (rendered < PauseFrames)
            {
                int frames = source.Render(block);
                Require(frames > 0, "Track ended during the startup envelope.");
                for (int frame = 0; frame < frames; frame++)
                {
                    float progress = Math.Min(1, (float)(rendered + frame) / (PauseFrames - 1));
                    float expected = HyperbolicFade.Gains(progress).Incoming / 4;
                    Require(Math.Abs(expected - block[frame * 2]) < .00001f, "Invalid startup sample.");
                }
                rendered += frames;
            }

            Require(session.Snapshot.Current?.Position == rendered * 5L / 4, "The outgoing cursor did not follow the faster rate.");
            Require(session.RequestMix(), "Could not start the immediate transition.");
            Require(source.Render(block) == BlockSize && block[1] == .25f, "The next track did not take over.");
            Require(session.Snapshot.Current is { Speed: 1, Position: BlockSize }, "The next track inherited the outgoing rate.");
            Require(!session.Snapshot.IsMixing && session.Seek(second, Rate) && session.TrySetSpeed(second, .925),
                "Seek and fine speed adjustments did not return after promotion.");
            Require(session.Snapshot.Current is { Speed: .925, Position: Rate }, "The promoted deck ignored the adjustment.");
        }), CancellationToken.None);
    }

    private static async Task CheckFeedSelection(CachedTrack first, CachedTrack second)
    {
        using var session = new QueuePlaybackSession();
        session.SetFirst(first);
        Require(session.SetNext(second), "Could not queue the next track.");
        session.SetQueueEnabled(false);
        Require(!session.RequestMix(), "Recommendations fell back to the queue.");
        Require(session.Seek(first, first.Waveform.TotalFrames - 1), "Could not seek to the end.");
        var block = new float[BlockSize * PlaybackFormat.Channels];
        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == 1 && source.Render(block) == 0, "The inactive queue advanced after the track ended.");
            Require(session.Snapshot.Current?.Track == first && session.Snapshot.Incoming is null, "Inactive queue replaced the track.");
        }), 0, CancellationToken.None);

        session.SetQueueEnabled(true);
        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == BlockSize && session.Snapshot.Current?.Track == second, "Re-enabling the queue did not restore the next track.");
        }), 0, CancellationToken.None);
    }

    /// <summary>Checks that moving the active row to the end clears its successor without seeking.</summary>
    private static async Task CheckReplaceSuccessor(CachedTrack first, CachedTrack second)
    {
        using var session = new QueuePlaybackSession();
        session.SetFirst(first);
        Require(session.SetNext(second, first), "Could not set a successor for the active track.");
        Require(session.Seek(first, first.Waveform.TotalFrames - 1), "Could not seek to the last frame.");
        var before = session.Snapshot.Current;
        Require(session.SetNext(null, first), "Could not clear the successor after moving the active row.");
        Require(session.Snapshot.Current == before && !session.RequestMix(), "Clearing the successor changed the cursor or left a pending mix.");
        var block = new float[BlockSize * PlaybackFormat.Channels];
        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == 1 && source.Render(block) == 0 && session.Snapshot.Current?.Track == first,
                "A cleared successor was still played.");
        }), 0, CancellationToken.None);

        Require(session.SetNext(second, first) && session.RequestMix(), "Moving the active row back could not restore the successor.");
        Require(!session.SetNext(null, first), "Changing the queue undid an accepted transition request.");
        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == BlockSize && session.Snapshot.Current?.Track == second,
                "The restored successor was not promoted.");
            Require(!session.SetNext(first, first), "A stale request changed the new track's successor.");
        }), 0, CancellationToken.None);
    }

    private static async Task CheckClearingPlaybackSuccessor(CachedTrack first, CachedTrack second)
    {
        using var session = new QueuePlaybackSession();
        session.SetFirst(first);
        Require(session.SetNext(second, first) && session.RequestMix(), "Could not request the pending mix.");
        var before = session.Snapshot.Current;
        Require(session.SetNext(null) && !session.Snapshot.IsMixing && session.Snapshot.Current == before,
            "Clearing the successor left a pending mix or moved the current deck.");

        Require(session.SetNext(second, first) && session.RequestMix(), "Could not start the second mix.");
        var block = new float[BlockSize * PlaybackFormat.Channels];
        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == BlockSize && session.Snapshot.Incoming?.Track == second,
                "The transition did not reach the audio output.");
            Require(!session.SetNext(null), "Clearing interrupted a transition already being rendered.");
            while (source.Render(block) > 0) { }
            Require(session.Snapshot is { IsMixing: false, Current.Track: var track } && track == second,
                "The committed transition did not finish after clearing.");
        }), 0, CancellationToken.None);
    }

    /// <summary>Verifies that repeat fills the block across the loop boundary and leaves manual mixing available.</summary>
    private static async Task CheckRepeatOne(CachedTrack first, CachedTrack second)
    {
        using var session = new QueuePlaybackSession();
        session.SetFirst(first);
        Require(session.SetNext(second), "Could not arm the next track.");
        session.SetRepeatOne(true);
        Require(session.Seek(first, first.Waveform.TotalFrames - 3), "Could not place the cursor before the loop boundary.");
        var block = new float[BlockSize * PlaybackFormat.Channels];
        await session.RunAsync(new InMemoryOutput(source =>
        {
            Require(source.Render(block) == BlockSize, "Repeat left a gap in the next audio block.");
            Require(session.Snapshot.Current is { Position: BlockSize - 3 } current && current.Track == first &&
                session.Snapshot.Incoming is null, "Repeat did not take precedence over automix.");
            for (int i = 0; i < block.Length; i += 2)
            {
                Require(block[i] == .25f && block[i + 1] == 0, "A successor or silence leaked into the repeat loop.");
            }
            session.SetCrossfadeDuration(0);
            Require(session.RequestMix() && source.Render(block) == BlockSize && session.Snapshot.Current?.Track == second,
                "Repeat prevented a manual track change.");
            session.SetRepeatOne(false);
            Require(session.Seek(second, second.Waveform.TotalFrames - 1) && source.Render(block) == 1 && source.Render(block) == 0,
                "Playback did not stop at the end after repeat was disabled.");
        }), 0, CancellationToken.None);
    }

    /// <summary>Confirms that the speaker output and FFT both receive the filtered master.</summary>
    private static async Task CheckMasterEqualizer(string directory)
    {
        const int band = 4;
        const int toneFrames = Rate;
        string path = Path.Combine(directory, "tone.pcm");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            for (int frame = 0; frame < toneFrames; frame++)
            {
                short sample = (short)(1024 * Math.Sin(2 * Math.PI * 1000 * frame / Rate));
                writer.Write(sample);
                writer.Write((short)0);
            }
        }
        var tone = new CachedTrack("tone", path, new TrackWaveform([], toneFrames, Rate));
        Require(EqualizerSettings.Frequencies.SequenceEqual([60, 170, 310, 600, 1000, 3000, 6000, 12000, 14000, 16000]),
            "The master equalizer frequencies changed.");
        var flat = EqualizerSettings.Flat;
        var boost = flat.WithGain(band, 12);
        var cut = flat.WithGain(band, -12).WithEnabled(true);
        var dry = await Measure(boost);
        var boosted = await Measure(boost.WithEnabled(true));
        var cutResult = await Measure(cut);
        var raised = await Measure(flat.WithOutputGain(6).WithEnabled(true));
        var bypassed = await Measure(flat.WithOutputGain(12));
        Require(Math.Abs(boosted.Rms / dry.Rms - Math.Pow(10, 12d / 20)) < .05 &&
            Math.Abs(cutResult.Rms / dry.Rms - Math.Pow(10, -12d / 20)) < .015, "The selected band did not change the output by the requested gain.");
        Require(boosted.Spectrum > dry.Spectrum && dry.Spectrum > cutResult.Spectrum, "The master spectrum did not follow the filtered output.");
        Require(Math.Abs(raised.Rms / dry.Rms - Math.Pow(10, 6d / 20)) < .02 && raised.Spectrum > dry.Spectrum,
            "The overall gain did not reach both the audio output and the FFT.");
        Require(bypassed.Rms == dry.Rms, "The disabled equalizer still applied overall gain to PCM.");
        Require(bypassed.Spectrum == dry.Spectrum,
            $"The disabled equalizer changed the spectrum for the same PCM window: dry={dry.Spectrum:R}, bypass={bypassed.Spectrum:R}.");

        async Task<(double Rms, float Spectrum)> Measure(EqualizerSettings settings)
        {
            using var session = new QueuePlaybackSession();
            session.SetFirst(tone);
            session.SetEqualizer(settings);
            var block = new float[BlockSize * PlaybackFormat.Channels];
            var levels = new float[PlaybackFormat.SpectrumBars];
            double rms = 0;
            await session.RunAsync(new InMemoryOutput(source =>
            {
                // The asynchronous spectrum worker publishes only the newest captured
                // window. Rendering the entire track in a tight loop makes different
                // measurements observe different FFT windows, including trailing silence.
                // Wait for each hop after the initial analysis window. Stop well
                // before EOF so every profile is measured on the same full-tone block.
                long version = 0;
                const int blocks = 40;
                for (int i = 0; i < blocks; i++)
                {
                    Require(source.Render(block) == BlockSize, "The equalizer test tone ended prematurely.");
                    double sum = 0;
                    for (int sample = 0; sample < block.Length; sample += 2)
                    {
                        Require(block[sample + 1] == 0 && float.IsFinite(block[sample]), "The stereo filter linked the channels or produced non-finite output.");
                        sum += block[sample] * block[sample];
                    }
                    rms = Math.Sqrt(sum / BlockSize);
                    if ((i + 1) * BlockSize >= MixedPlayback.SpectrumWindow)
                    {
                        Require(SpinWait.SpinUntil(() => session.Spectrum!.TryReadSpectrum(levels, ref version),
                            TimeSpan.FromSeconds(5)), $"No master spectrum snapshot for tone block {i + 1}.");
                    }
                }
            }), 0, CancellationToken.None);
            return (rms, levels.Max());
        }
    }

    /// <summary>An output error must not leave a published mixer after the worker exits.</summary>
    private static async Task CheckPlaybackSessionFailureCleanup(CachedTrack track)
    {
        await CheckQueueSessionLifecycle(track);
        var session = new PlaybackSession(new InMemoryOutput(_ =>
            throw new IOException("Synthetic output failure")), new DeckVolumes(), track, 0, null, 0);
        try
        {
            await session.RunAsync(CancellationToken.None);
            throw new InvalidOperationException("Expected output failure was swallowed.");
        }
        catch (IOException ex) when (ex.Message == "Synthetic output failure")
        {
            Require(session.Spectrum is null, "A failed playback run retained a stale mixer.");
        }
    }
    private static async Task CheckQueueSessionLifecycle(CachedTrack track)
    {
        using var session = new QueuePlaybackSession();
        session.SetFirst(track);
        try { await session.RunAsync(null!,0,default); throw new InvalidOperationException("Null output accepted."); }
        catch (ArgumentNullException) { }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await session.RunAsync(new InMemoryOutput(_ => throw new Exception("Cancelled output started.")),0,cancelled.Token); throw new InvalidOperationException("Cancelled run succeeded."); }
        catch (OperationCanceledException) { }
        try { await session.RunAsync(new InMemoryOutput(_ => throw new IOException("queue output fault")),0,default); throw new InvalidOperationException("Queue output fault hidden."); }
        catch (IOException ex) when (ex.Message == "queue output fault") { }
        Require(session.Spectrum is null,"Failed queue output retained a published mixer.");
        session.SetVisualDelay(100);
        await session.RunAsync(new InMemoryOutput(source =>
        {
            var block = new float[BlockSize * PlaybackFormat.Channels];
            Require(source.Render(block) == BlockSize && session.PresentedSnapshot.Current?.Position == 0,
                "Restart did not apply the stored visual delay.");
            session.SetVisualDelay(0);
            Require(session.PresentedSnapshot.Current?.Position == BlockSize,"Active run did not apply the new delay.");
        }),0,default);
        Require(session.Spectrum is null,"Completed queue output retained a published mixer.");
    }

    private static async Task CheckConcurrentQueueControl(CachedTrack track)
    {
        using var queue = new QueueSource();
        queue.SetFirst(track);
        queue.SetRepeatOne(true);
        using var start = new ManualResetEventSlim(false);
        var render = Task.Run(() =>
        {
            var block = new float[BlockSize * PlaybackFormat.Channels];
            start.Wait();
            for (int i = 0; i < 256; i++)
            {
                Require(queue.Read(block) == BlockSize, "Concurrent transport interrupted rendering.");
                for (int sample = 0; sample < block.Length; sample += 2)
                    Require(Math.Abs(block[sample] - .25f) < .0001f && Math.Abs(block[sample + 1]) < .0001f,
                        "Concurrent transport corrupted PCM.");
                Thread.Yield();
            }
        });
        var control = Task.Run(() =>
        {
            start.Wait();
            for (int i = 0; i < 128; i++)
            {
                Require(queue.TrySeek(track, i * 37L), "Concurrent seek was lost.");
                Require(queue.TrySetSpeed(track, i % 2 == 0 ? .95 : 1.05), "Concurrent speed edit was lost.");
                Require(queue.Snapshot.Current?.Track == track, "Concurrent control changed the current deck.");
                Thread.Yield();
            }
        });
        start.Set();
        await Task.WhenAll(render, control).WaitAsync(TimeSpan.FromSeconds(15));
        Console.WriteLine("OK: concurrent queue rendering and transport control.");
    }
}




