# R17 — Final acceptance, first verification pass

See also the [read-ahead interruption and schema 2 follow-up](analyzer-v2-r17-readiness.md). This document records the first pass.

Baseline: `0d55c4164f3d617ae266f7f51b390bcd878fb210` (open #363);
the preceding code revision `ac0bd3609ff6e42b02b749859f785f27b1726cdc`
passed [fast CI](https://github.com/ivmu5/LavPulse/actions/runs/53112400645).
The R17 contract includes the entire analyzer and app, not just automix.
This pass adds focused missing regression evidence; it does not mark the
whole contract accepted or change the runtime algorithm.

## Baseline and bounded verification

Hypothesis: the existing phase-aware renderer may have correct reported
positions while a sample is omitted, repeated, read from the wrong voice,
or mixed at the wrong gain when a non-block-aligned boundary is crossed.
Existing tests verify scalar/SIMD fade parity, queue positions, default and
manual fallbacks, stale rhythm and PCM prefetch. Add an independent sample
coordinate oracle around the actual synchronous QueueSource render path.
Budget: 13 deterministic cases, five configured nonzero aligned windows
(2.5/4/6/8/12 seconds), two 14-second stereo frame-coded PCM16 files and
six block sizes including one-frame reads and reads exceeding a native
block. No encoded input, audio output, musical recordings or training
data is necessary for this test.

- Exact unity-rate frame coordinates and stereo channel provenance before,
  during and after each transition. The expected boundary derives from a
  fixed 120 BPM fixture, not from either planner's result.
- During overlap, compare each rendered sample to the public scalar fade
  contract applied to independently computed source coordinates. Outside
  the overlap compare exactly. Tolerance during overlap: 2e-6 absolute
  amplitude for scalar/SIMD arithmetic; all samples must be finite.
  The bounded test signal is not a clipping/limiting stress test.
- Verify promotion to the other deck, incoming cursor, unity speed, and
  exactly one trace event with correct coordinates/reason for each enabled
  automatic start. With intelligent mode off, require no intelligent events.
- Negative cases: ordinary mode, missing rhythm, valid earlier rhythm but
  unmetered tail, weak grid, zero overlap, and R16's centered-only drift
  fixture (must still use the legacy fallback today).
- End when the fixed cases pass or report the first failing frame. No
  threshold tuning or widening, no new renderer or production test hook.

The checks run automatically in `dotnet run --project
tests/Laveyana.Audio.Playback.Checks -c Release`. Execution requires
.NET 10; local executor lacks an SDK. [Fast CI at 6d03ba0](https://github.com/ivmu5/LavPulse/actions/runs/53115985183)
passed all standalone and integrated Playback checks, including the exact
R17 result: 13 cases, 2,600,034 frames, no sample or trace discrepancy in
the bounded synchronous fixtures. The 840 R16 controls retained their
previous counts. Native platform builds were skipped by fast CI.

## Executed transition duration study

The R15 Python archive audit now groups the **audited retained rows** by their
actual configured fade duration, not by the setting at export time. It
reports aligned/fallback starts, zero-overlap promotions, observed readiness
waits, actual overlap min/mean/max and reason counts per window. Phase means
and maxima use only executed aligned-start records, not planned metrics from
rejected or stale plans. Lifetime counts remain separate; a scoped or
historical export without the retained trace cannot manufacture a per-window
summary. The unity-speed geometry audit also rejects an actual fallback
overlap extending beyond the remaining outgoing source frames. The scope
remains start decisions, not transition completion, glitches or perception.

```sh
python3 tools/rhythm/audit_automix_trace.py /private/LavPulse_Diagnostics.zip
python3 -m unittest discover -s tools/rhythm -p test_audit_automix_trace.py -v
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --automix-study /private/LavPulse_Diagnostics.zip
```

Eleven local standard-library audit tests passed, including mixed 0/2500/4000 ms
trace evidence, exclusion of a rejected plan's phase metrics, trace absence, untraced lifetime counts isolated from window summaries,
and an impossible fallback tail. The short Python suite is included in fast CI. At the time
of this note, [fast CI at 008465c](https://github.com/ivmu5/LavPulse/actions/runs/53116167540)
for the expanded Python step was still in progress; the C# test code is
unchanged from 6d03ba0. The user archive from 2026-12-31 was also checked locally: the audit
explicitly rejected its absent trace schema (exit 2). It predates R15 and
does not establish a current-version observed window distribution.
The R16 study is a separate machine rhythm projection and must never be
joined to anonymous actual starts as if they were identified pair outcomes.

## Whole-contract acceptance inventory

The following is evidence from the **baseline** fast CI log, not a
claim that every associated production scenario or all native devices pass.
Do not duplicate these checks merely to increase the count.

| R17 area | Demonstrated automated evidence at baseline | Remaining / not demonstrated |
|---|---|---|
| Silence, noise, tempo changes, rhythmic breaks | Silent beat-grid suppression, irregular-noise suppression, syncopation, variable tempo, independent sections, octave decisions, quiet-master invariance | Independently labeled real mashups, polyrhythm, live/variable BPM, long recordings, per-genre holdout |
| Format, channels, nonfinite and corrupted input | WAV import, mono, 24-bit and 96 kHz downsampling, malformed-file cleanup, saturation/finite decoder samples, anti-phase tonality, prefetch fault/EOF, LPTR corruption | Full rate/channel/codec and NaN/Inf fault matrix on platform decoders; real clipping and listening quality |
| MP3, seek and duration | MP3 properties across read-ahead windows, platform decode retry/cancellation, PCM seek and native-head checks, short-tail termination | Sample-accurate encoder delay/padding and VBR seek across independent encoded fixtures; long/native runs |
| Cache, user data and cancellation | Relocation/rollback, durable track copies and queue restore, profile/cache recovery, bounded archive ownership and worker drain, accepted-grid reset, concurrent transport edits | Device process kill/restart, interrupted writes under storage pressure, high-load migration and resource measurements |
| Audio engine | Equalizer, envelope and PCM prefetch parity, warm render allocations, coherent trace, safe ordinary/manual fallback, R16 geometry controls | Deterministic successor-readiness interruption at aligned boundary, long device runs with pressure, actual completions and listening |
| UI / native targets | Managed shared UI ownership, preferences, waveform geometry, list virtualization, native-head presentation model and 60/120 FPS calculations | Windows/Android native build, x64/ARM64 deployed output, AOT/trimming, actual device synchronization and interactive usability |

The 840 R16 synthetic configurations yielded 201 baseline and 321
centered admissions, 120 recovered, zero lost and 82 common heuristic
score improvements. These are geometry controls, not genre-quality
metrics. No quantitative before/after real-track accuracy result can
be derived from the historical user report or these fixtures.

| Evaluation domain | Before | After | Status |
|---|---|---|---|
| R16 fixed geometry | 201 / 840 | 321 / 840 research-only | Automated mechanical comparison |
| DnB, Jungle, Breakbeat, Dubstep | Not measured on matched independent cohort | Not measured | Need grouped labels |
| House, Techno, Hip-Hop, Pop | Not measured on matched independent cohort | Not measured | Need grouped labels |
| Rock, Jazz, live | Not measured on matched independent cohort | Not measured | Need grouped labels |
| Real unmetered/negative controls | Not measured | Not measured | Need independent labels and rejection evidence |

Use the established R02 corpus and scoring contracts for baseline and
candidate comparisons on the same permitted local content. Freeze
acceptance tolerances on development groups before opening independent
holdout; no user taps as ground truth, no synthetic control masquerading
as a genre cohort, no missing-reference suppression. Do not fetch/upload
protected source audio or user diagnostic archives into public CI.

## Fresh device protocol (Windows and Android)

1. Build the exact candidate revision locally, record git SHA, OS, CPU/ABI,
   output device, audio buffer/latency settings and whether AOT is enabled.
   Keep the previously accepted build for a matched baseline where possible.
2. Select a small fixed queue of locally owned tracks: clear same-speed
   compatible rhythm, similar but drifting tempo, octave/different tempo,
   quiet or unmetered intro/tail, weak/no grid, accepted/reset corrections.
   Record independent pair labels and direction privately before testing.
3. Enable Audio diagnostic collection at Basic (Стандартная) or higher; use full
   current-session export without track/date/error filters. In playback
   settings turn on Automix and Intelligent automix. Keep PCM speed 1,
   normalization, output device and other settings fixed for comparison.
4. Exercise each queue first with intelligent mode off (ordinary reference),
   then on at 2.5 and 4 seconds. Start far enough ahead of the boundary for
   preparation; allow each transition to finish naturally. Do not infer
   completion from a start counter. Use the same queue order; export
   sessions separately or preserve a local mapping of runs. Stop before
   the 64-start history overwrites evidence. Note each audible defect,
   unexpected overlap, clipping, transition interruption, output delay
   or wrong deck promotion. The ordinary reference is intentionally absent
   from the intelligent trace; record it separately.
5. Exercise seek beyond boundary, edit/reset accepted rhythm, switch the
   option during a running fade, pause/resume, queue edit/replacement,
   and separately a heavy CPU/storage load. Capture render deadline and
   starvation statistics and observe actual device-head/deck synchronization
   including output device changes. Keep this stress run separate from the
   clean matched comparisons. Verify clean process restart and recovery.
6. Export reports for each platform and settings cohort (not source tracks).
   Audit numeric summaries with the commands above. Keep listening labels
   independent and locally mapped; the anonymous trace is retained starts
   only. Report baseline/candidate resource distributions and real outcomes,
   including all rejected examples. A higher acceptance count alone is not
   an improvement if new unsafe or perceptually worse transitions appear.

## Decision / blockers

The original planner stays the only production planner. The existing
opt-in switch and ordinary crossfade are the rollback path; there is no
package version, public API, serialized schema or default duration change.
No release/merge or production phase-centering enablement is implied.
R17 is still partial verification. The integrated frame-level checks passed;
independent before/after genre comparisons and negative-control evidence
are missing, and Windows/Android (including native AOT/ABI, audio/device
performance and UI) still need to be exercised. The broader independent
R01–R16 acceptance items remain open. Reassess coverage on fresh reports before selecting any new
experimental algorithm or longer default overlap.
