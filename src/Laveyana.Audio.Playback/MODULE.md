# Laveyana.Audio.Playback

Playback is the composition layer for prepared PCM, transport, queue mixing,
render control and platform output contracts. It depends on the reusable Audio
modules listed in modules.json, not on native UI, Storage or Scheduling.
Existing LavPulse product license applies.

- `TrackPreparation` adapts Analysis.Encoded, exposes the legacy import and
  metadata API, and takes ownership of `CachedTrack` PCM only after
  preparation succeeds. Independent callers should use Analysis.Encoded
  or Analysis.Pipeline instead of constructing a playback session.
- `PlaybackSession` owns its run and readers, but callers retain prepared
  track files until playback completes. The host chooses native audio output.
- Queue and mixed playback coordinate independent source cursors, transitions,
  equalization, spectrum snapshots and render telemetry. Keep blocking
  preparation and storage I/O outside the render callback. QueuePlaybackSession
  supports an immediate visual delay or SetVisualDelayGradually for live
  deck/spectrum compensation; audio transport is unchanged.
- `CachedTrack.AcceptedRhythm` is an explicit, atomically published runtime
  snapshot validated against the PCM timeline. `EffectiveRhythm` falls back to
  the original machine grid. Treat rhythm arrays as read-only; publication
  copies candidate arrays on the control path, never during rendering. The
  application owns consent, baseline/version matching and durable acceptance.
  Manual overlays can retain clipped sections of one to three confirmed beats;
  these are inherited fragments, not independently reliable mixing anchors.
  Seek remains an exact frame request; an unaccepted preview never changes transport.
- Intelligent automatic mixing is separately opt-in. The control path builds
  a bounded tail-alignment plan from the exact effective rhythm references,
  locally supported beats and available compatibility evidence. The render
  owner consumes a valid plan without analysis, allocation, time stretching,
  pitch changes or skipping PCM. The configured fade is a maximum; a phase
  aligned fade may start up to one second (and at most one third of the maximum
  overlap) later while still reaching the outgoing end. Missing or changed
  evidence, incompatible timing/harmony and missed boundaries return to the
  existing time fade. Manual mixing, repeat-one and active fades are unchanged.
  `QueuePlaybackSession.MixPreview` exposes the selected start and bounded
  eligible alternative starts from the same prepared production decision, only
  while its exact tracks, rhythm evidence, settings and remaining position are
  still eligible. It is advisory (PCM readiness can still force fallback), does
  not alter playback, and requires no new planning during UI polling.
  Aligned/fallback counts describe actual starts while enabled.
- Existing legacy public namespaces, type forwards and persisted shapes are
  intentional compatibility surfaces, not duplicate implementations; retain
  them until an explicitly planned breaking version.

## Verification

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

The consumer checks exercise module interoperability, imports, queue
behavior, compatibility, diagnostics and resource usage. Native platform
builds and real device acceptance require their own checks.

The aggregate compatibility check verifies the entire explicit forwarding set and owners, and pins the migration-critical public signatures. See [module acceptance](../../docs/architecture/audio-module-acceptance.md).





## Enhanced intelligent automix (experimental)

The app enables the extended policy by default for new preferences and honors saved opt-outs.
`ConfigureMix` atomically configures automatic queue advancement, intelligent transitions
and the overlap. Manual intelligent switching is independent of automatic queue advancement.
Library consumers can also use the existing independent setters.
The original unwarped tail planner remains the first choice. If insufficient,
the enhanced planner tests direct and 2:1/1:2 beat correspondences plus a bounded
0.8–1.2 incoming tempo ratio, with local supported beats, phase and harmony gates.
If the beginning cannot be aligned, the search considers the first 64 beats within
30 seconds. Only the incoming deck changes rate or entry position. Prepared PCM
uses stereo-linked WSOLA, one background worker with cancellable superseded work,
and no audio callback waits. After promotion a one- to four-second tempo release
returns to unit rate and an exact contiguous native PCM boundary. The original
cache is never modified. The source clock is nominal within the grain search
tolerance, not a sample-accurate perceptual beat guarantee. Manual next may wait
at most a second for an eligible start; absent or missed plans fall back.
The status and schema-3/4 trace expose preparation, manual starts, metric strides,
planned and actual nonzero incoming entry,
planned/applied incoming rate and actual execution. Device listening is required
before considering the experimental algorithm production-quality.


## Continuous master tempo (opt-in)

`SetMasterTempoEnabled` keeps a successful intelligent incoming tempo after
promotion. A correction within twelve percent is retained for the session;
larger changes converge toward native tempo at one percentage point of rate
per second. The next tail is planned in output-frame coordinates using the
settled outgoing rate, including existing half-/double-time evidence.
Unsupported rhythm, unsettled rate or missing prepared PCM still takes the
ordinary native-rate fallback (the shared target then reseeds). No claim of
alignment is made for those transitions.

The prepared overlap ends on a native PCM boundary without the old release.
A bounded stereo WSOLA stream (40 ms grains, 20 ms hop) then maintains the
rate with no interpolation-induced pitch shift. Buffers belong to the voice;
the native reader supplies sequential source samples and the public cursor
reports the nominal audible position rather than its look-ahead. Render work
is bounded, and unavailable prefetched samples never cause a synchronous wait.
The nominal clock is not a sample-accurate perceptual beat guarantee. The
rate is local-region-based, not continuous variable-beat-grid warping.
Device listening and real-time performance validation remain required.


## Manual deck preparation

The optional legacy two-deck queue preparation API is enabled independently through
`QueuePlaybackSession.SetManualDeckMode`. `PreparedDeck` exposes the silent
successor's cue and desired rate without making it part of the audible snapshot.
Only an explicit mix request primes the reader and starts a transition, normally
at the next usable outgoing beat within 1.5 seconds. When timing evidence is
missing or readiness is delayed this is not guaranteed beat alignment.
The prepared position and tempo survive promotion; rates are bounded to 0.8–1.2.
The current tempo goal uses the existing bounded stereo streaming WSOLA.
No recommendation or automatic queue advancement is performed in this mode.


## Independent DJ workspace (Windows experiment)

`DjPlaybackSession` owns four independent physical transport slots, their PCM
readers and bounded streaming tempo processors. All share one native output
and a single render owner. Loading, seeking and setting a rate on a stopped
deck do not produce sound. Starting a deck is explicit, and every deck has
independent gain, position and rate. A prepared deck can match the local
tempo of an already-playing reference, subject to valid beat evidence and
the existing 0.8–1.2 stretch limits; this is not a phase-alignment guarantee.
The audible snapshot uses the presentation delay and the source clock remains
nominal under WSOLA. The ordinary queue session is separate and never runs a
second audio output concurrently. The host retains loaded and pending cached
tracks until their readers are released. See [Windows DJ workflow](../../docs/windows-manual-dj-workflow.md).
