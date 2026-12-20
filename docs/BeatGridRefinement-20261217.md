# BeatGrid refinement: December 17, 2026 diagnostic replay

Base analyzer: `3ee6962d15dc5419395a8532393931222f91cf05`, trace schema 18.

This change is a bounded second opinion after the existing production analysis. It
preserves the original beat coordinates and verifies a faster octave through
low/mid-band attack evidence at existing and intermediate beats. It compares
the latter with quarter subdivisions, requires evidence in both halves of an
already confirmed stable section, avoids ambiguous near-240 BPM promotions and
does not extrapolate outside the section or replace uncertain predictions.
Adjacent same-rate sections must agree before the metric level is changed.
Stable section BPM is estimated from actual beat intervals rather than tempo
search bins. Window evidence remains unmodified for diagnostics.

## Offline evidence (development data, not independent validation)

Replayed the proposed selection on exported 100 Hz PCM energy, confirmed beat
frames, predictions and section boundaries from
`LavPulse_Report_20261217_160020.zip`. Evaluation used the matching synthetic
BeatGrid Test Pack references, a one-to-one ±20 ms matching tolerance and an
experimental +1105/44100 s reference offset to account for the MP3 timeline.
That offset was applied **only in evaluation**, never in the algorithm.

| Track | Baseline F1 | Proposed F1 | Proposed BPM |
| --- | ---: | ---: | --- |
| BG01 | 1.0000 | 1.0000 | 127.992 |
| BG02 | .6321 | .9494 | 174.302 |
| BG03 | 1.0000 | 1.0000 | 90.021 |
| BG04 | .6667 | .6667 | 70.003 |
| BG05 | .5238 | .6816 | 155.213 |
| BG06 | .9896 | .9896 | 124.042 |
| BG07 | .5596 | .8405 | 172.515 |
| BG08 | .2363 | .2363 | 88.243 / 87.650 |
| BG09 | .5833 | .9327 | 132.051 |
| BG10 | .8638 | .9861 | 128.111 / 173.874 / 128.011 |
| BG11 | .6642 | .6642 | variable, incorrect metric level remains |
| BG12 | .6641 | .9971 | 174.375 |
| BG13 | .9554 | .9554 | 108.020 |
| BG14 | .4000 | .4000 | 78.630 |

Six tracks gained F1; eight did not change. The reference-free decision rule
was developed against these tracks, so this is not a blind test. This replay
was implemented in Python; it is not an execution of the modified C# build.
The source environment lacked a .NET SDK, so compilation, full CI, memory and
runtime measurements are not yet established. BG15 was absent from the export.

No decoder offsets, diagnostic-only candidate paths, format contracts,
cache invalidation, or release versions were changed. Previously stored
analysis will need an explicit rescan to exercise this algorithm.

## Remaining work / merge gates

- Run all playback checks, including the new synthetic tests.
- Run a fresh end-to-end report for the MP3 and WAV packs, including BG15,
  compare raw timeline and compensated metrics separately.
- Evaluate real slow tracks, fast tracks, offbeat bass and triplets, not only
  synthetic training examples. A plausible subdivision is not proof of meter.
- Measure runtime and allocations on Windows and Android.
- BG04, BG08, BG11 and BG14 still need distinct solutions (metrical ambiguity,
  post-break phase, continuous variable tempo and ternary interpretation).
- Verify MP3 encoder delay and padding against decoded PCM and playback
  coordinates before changing decoder behavior. Do not subtract a constant
  offset from every grid.


## Follow-up: phase clock and continuous tempo integration

The first revision's GitHub Actions Playback checks job succeeded
(run 50063039866, head cfef3ebe43fbe857233eddda83ad11227042dfbe).
Full platform builds and performance benchmarks were skipped by that workflow.

The follow-up introduces:

- `RhythmPhaseClock.TryFit`: bounded least-squares clocks (up to 17 beats)
  with onset support, residual, interval and local-tempo stability checks.
  Section phase transitions use measured endpoint periods and a gap-length
  dependent uncertainty instead of a quantized window BPM. A long gap with
  insufficient clock evidence contributes no phase prior.
- `RhythmPhaseClock.PredictGaps`: unconfirmed predictions only, with
  compatible phase, tempo, bounded distance, sufficient independent evidence
  at both endpoints, and no contradictory prior predictions. Confirmed
  coordinates, sections and existing predictions are unchanged. Predictions
  do not authorize a beat in mixing or a local BPM in an unsupported gap.
- `NextBeatSpacing`: integrate the piecewise-linear tempo curve to advance
  exactly one nominal beat before applying the existing measured onset
  correction. Constant tempo and clamped endpoint behavior are retained.

A standalone numerical check of the synthetic 174.37 BPM fixture (not the C#
analyzer) produced 32 interpolated missing positions with maximum error of
one 48 kHz sample versus the rounded reference lattice. This is an ideal
stable-clock fixture, not a result for BG08. Its actual report has only one
phase candidate on the second section; the current change does not establish
that this track's phase is recovered. BG11 still needs a correct metric and
tempo trajectory; integration cannot repair incorrectly selected BPMs.

Regression checks cover stable fractional clocks, true phase resets,
conflicting and compatible existing predictions, insufficient onset support,
cancellation, ramps in both directions and exact window crossing. New CI
results and fresh end-to-end WAV/MP3 reports are required before merging.
The decoder timeline, ternary interpretation and release/cache versions remain
unchanged.
