# R17 follow-up — read-ahead interruption and completion evidence

Baseline: `f0f7a4ba7c7c8f7fcc08fc79c73127832d5c5535` (#363).
The previous complete fast CI run
[53116526866](https://github.com/ivmu5/LavPulse/actions/runs/53116526866)
and the expanded Python audit step at
[53116167540](https://github.com/ivmu5/LavPulse/actions/runs/53116167540)
both passed. The previous R17 pass validated 13 synchronous frame-level
cases (2,600,034 PCM frames) but did not deliberately interrupt the live
read-ahead worker. A start event did not establish that the queue had
completed its overlap or whether it had substituted PCM.

## Bounded readiness experiment

Hypothesis: read-ahead starvation at the exact planned boundary can
invalidate a previously admissible overlap if the outgoing voice advances,
while starvation during a running fade must preserve both source cursors
and fade progress. The desired behavior is the existing ordinary fallback
or recovery, not an earlier start, rewind, new timing policy or rate change.

The checks inject a seekable held memory stream into the actual
`CachedPcmSource` / `PcmReadAhead` worker. The internal source factory is
used only when preparing voices, never by the render path. Production
file opens, worker lifetime, queue behavior, public PCM entry points,
fade curve and planner remain unchanged. The outgoing source is a real
synchronous file reader in two controls to isolate incoming readiness;
the remaining control also holds the outgoing prefetch stream. This is not a
native decoder or hardware load benchmark.

The fixed test budget is three cases, eight-second stereo frame-coded
PCM16 input, 120 BPM with a known 6,000-frame phase offset, and a 2.5 s
maximum overlap (114,000-frame admissible tail). Worker stalls are set
with explicit gates; the sole render owner may await released pages
outside its Read call. Bounded deadlines and finally-based gate release
prevent an assertion from stranding a worker.

| Control | Expected observable behavior |
|---|---|
| Incoming page zero held, outgoing ready | Continue the outgoing source unchanged for one block; no false start or injected silence. When the incoming page arrives, use the shorter ordinary overlap and report `SuccessorNotReadyAtBoundary`. |
| Both first pages held at the selected boundary | Substitute one silent block without moving either cursor or counting a start. Recover at the same aligned coordinates, including the existing 128-frame gain ramp; record the prior readiness wait, but exclude the pre-start gap from completion totals. |
| Incoming second page held during the fade | Start at the correct aligned position, substitute one silent block when the second page is unavailable, freeze both cursors and fade progress, resume at the exact next PCM frame with the existing recovery ramp. Count one start and one observed promotion with exactly one block of substituted PCM. |

All three controls compare the actual stereo PCM to independently computed
source samples and the public scalar fade envelope through promotion and
continued playback of the incoming deck. Assert exact cursor positions,
start reasons, trace counts, lifetime starvation counters, completion
counters and worker-owned stream disposal. The 13 existing synchronous
controls also require observed completion with zero substituted frames,
including zero-overlap promotion. No claims about real musical tracks,
latency, pressure, or audible quality follow from these fixtures.

## Diagnostic trace schema 2

The existing 64-row opt-in numeric ring is still a start history, not
an event journal. At successful queue promotion, the render owner
updates the same retained start once, under the existing sequence stamp.
Two nullable fields are added:
`completedReplacedFrames` and `completedStarvedReads`. They are both
blank until completion is recorded. Zero means an observed completed
overlap with no PCM substitutions, not missing evidence. The fields
count output frames replaced by silence and starvation chunks between
the captured start and promotion. Pre-start gaps belong only to the
existing lifetime PCM counters. No extra per-block instrumentation:
the two cumulative counters are sampled at the beginning and end.
No new records, track identities, audio samples, I/O, unbounded storage
or render-side allocations are introduced. A cleared/overwritten start
cannot reappear. If detailed tracing is off at promotion or the session
ends without promotion, no completion is claimed. A previously retained
start can receive a completion when tracing is enabled at promotion;
the existing lifetime PCM counters include the entire interval.

`configuration.json` declares schema 2 using the same snapshot as the
CSV. The archive summary distinguishes starts, observed queue promotions
and completed overlaps with substituted PCM. Native output may still
drop or distort samples after queue rendering; these fields do not
establish acoustic completion or discriminate a pending/aborted/unrecorded
transition.

The standard-library audit reads both schema 1 and schema 2; historical
schema 1 start histories do not fabricate completion or gap counts.
It validates paired completion fields, nonnegative gap counts bounded
by the maximum render block, and zero gaps for immediate promotion.
Per-window summaries separate observed completions, unknown completions
and gaps in completed overlaps, without folding retained samples into
lifetime rates. Fifteen local audit tests passed. At
`2e9c66293613c9d4ebc5a0015f81c5688df39075`,
[fast CI 53117802084](https://github.com/ivmu5/LavPulse/actions/runs/53117802084)
passed all independent module checks (including caching), the 23-test
combined Python corpus/confidence/automix suite, and integrated
Playback checks. The log confirms all 13 synchronous frame-level cases
(2,600,034 PCM frames), all three gated read-ahead interruptions with
exact fallback/recovery PCM and worker teardown, coherent bounded trace
snapshots, stale/disabled/duplicate completion protection, the archive
checks, and 100,000 warm trace start/completion pairs with 0 managed
bytes allocated. The fixed R16 geometry results are unchanged. This
executor has no local .NET SDK; native builds were skipped by fast CI
and physical devices/listening have not been tested.

## Data collection handoff

The production phase planner is unchanged and the R16 centered alternative
remains offline. Use the exact candidate build plus the protocol in
[R17](analyzer-v2-r17.md). On both Windows and Android:

- Playback > transition settings: enable Automix and Intelligent automix;
  keep speed at 1, use 2500 ms and 4000 ms in separate clean comparable
  runs. Also run the same queue with only intelligent mode disabled as
  the ordinary reference (not part of the intelligent trace).
- Diagnostics: Standard (Стандартная) or higher; Audio and preferably
  performance/analysis categories enabled. Use a full ZIP export including
  the journal, without date, track, operation, capture, or error-only
  filters. Include analysis evidence if already available, but not the
  original audio files. Export before 64 intelligent starts are overwritten.
- Let transitions finish naturally before exporting. Separately log seek,
  queue edits, output device changes, and stress/pressure cases; note
  subjective defects and expected compatible/incompatible pairs independently.
  No need to deliberately cause unsafe resource exhaustion.
- Save individual archives for each comparison cohort and device;
  preserve the build revision and settings. The schema 2 trace in
  `audio/intelligent-automix-starts.csv` now separates planned, started,
  completed and completed-with-PCM-gaps evidence.

The remaining independent acceptance gaps (genre and negative controls,
native device/AOT/ABI, high-load behavior and audible output) remain open.
Do not enable R16 phase centering or alter the default duration until
fresh evidence supports it. No release, package version, runtime planner
threshold, cache format, or user setting changes are included.
