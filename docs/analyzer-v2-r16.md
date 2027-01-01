# R16 — Preliminary transition coverage hypothesis

This is a descriptive screen on one historical Windows diagnostic export from
application revision `353053367ad0f5f72fdce1e61c69834b6a7e994d`, containing
14 analyzed tracks. The current analyzer, accepted overlays and R15 trace
were not available in that export. Only the exported confirmed beat
coordinates, tempo sections and frame totals were read; no PCM or original
audio was used or published. There are no independent negative controls or
pair-level perceptual labels, so this is not an accuracy or deployment gate.

## Hypothesis and bounded screen

Hypothesis: a substantial portion of the fallback decision space may stem
from the short configured tail overlap (2.5 s), even where tracks have
sufficient rhythm elsewhere. A longer *user-selected* overlap might admit
more candidates, without lowering confidence or changing playback rate.

For each historical track, screen the first four and last four confirmed
beats for a single enclosing section with confidence ≥ 0.45, matched-beat
count ≥ 3 and local tempo 40–240 BPM. For a window W, the first incoming
beat must be within min(0.75 s, W/3), all first four beats before W, and the
last four outgoing beats within the final W seconds. Both files must be
longer than W. For each of the 14 × 13 ordered, distinct track pairs, count
a potential pair only when both endpoint screens pass and the ratio of
their section BPMs differs from 1 by at most 3.5%. This is deliberately not
a parallel implementation of the planner: the screen ignores candidate
offsets, local phase, spacing, end-gap tolerance, actual successor
readiness, key, energy, dense overlap, PCM and perception. Passing the
screen is necessary evidence under these simplified assumptions, not an
aligned or successful transition.

| Window | Tracks passing intro screen | Tracks passing tail screen | Ordered pairs passing endpoint and BPM screen |
|---|---:|---:|---:|
| 2.5 s | 10 | 3 | 6 / 182 |
| 4 s | 12 | 13 | 17 / 182 |
| 6 s | 12 | 14 | 17 / 182 |
| 8 s | 12 | 14 | 17 / 182 |
| 12 s | 12 | 14 | 17 / 182 |

All 14 historical tracks had at least four confirmed beats and a qualifying
machine rhythm section in the simplified marker screen. This explains why
a track badge must not be interpreted as pairwise compatibility.
The median gap from the last confirmed beat to the file end was 1.15 s.

## Decision and next acceptance

The observed endpoint coverage improves between 2.5 and 4 s, but the
historical corpus is small and the tempo screen saturates thereafter.
Do not change the default crossfade window, tune confidence, introduce a
time-stretch engine, or promote a model from this result. A longer window
can increase unwanted overlap; actual R15 outcomes and listening evidence
are needed. The hypothesis is retained for grouped current-revision
evaluation; an unconditional longer fade and weaker confidence are not
justified. Collect fresh exports including both usable and unmetered
controls, evaluate transition outcomes at user-selected windows, measure
resource/latency effects and compare alternatives on independent tracks
before R17. Broader alternative signal representations, OOD and ensemble
research remains open.


## Phase-centering ablation (current planner revision)

Baseline: `23464a521eb0398b1b6dfad385479b7a80edf670` (#363; fast CI passed,
native builds skipped). The existing planner aligns the first incoming
confirmed beat exactly with an outgoing beat. Small, coherent tempo drift
can then accumulate in one direction, even when both local tempi satisfy
the strict 3.5% compatibility gate. The R16 alternative fits a single,
constant overlap start to **the same paired beats**; it does not change tempo,
pitch, rhythm snapshots, or the renderer.

| Candidate | Mean absolute error | Worst paired error |
|---|---:|---:|
| First-pair anchor | 1,050 frames (21.875 ms) | 2,100 frames (43.75 ms) |
| Constrained centered fit | 700 frames (14.583 ms) | 1,400 frames (29.167 ms) |

This controlled four-beat fixture uses a 24,000-frame outgoing pulse and
a 24,700-frame incoming pulse in a 2 s maximum overlap. Desired start
coordinates are 294,000, 293,300, 292,600 and 291,900. The original anchor
fails the 35 ms worst-error and 55%-of-tolerance mean gates; the constrained
integer-frame lower median (292,600) satisfies both. An independent exhaustive
integer interval check confirmed the minimum possible mean absolute error of
700 frames and the earliest minimizing start. These are geometric measurements,
not an audio quality or beat detection score.

The experimental fit intersects the per-pair allowable start intervals and the
existing overlap bounds. It preserves the exact incoming and outgoing overlap
beat membership, requires all previously admitted local rhythm, intro, tail,
tempo and known-harmony gates, checks the same maximum and mean phase errors,
and keeps the original candidate as a competing option under the unchanged
score. The lower median prefers the longer overlap when multiple integer starts
minimize L1 phase error. It cannot extend the user-selected maximum, count a beat
that already sounded before the overlap, or fix an octave-only tempo match.
The search remains capped at 16 anchors and 64 paired beats with a fixed
64-element stack buffer for the experimental fit. The normal renderer and
control-path entry point still use first-pair anchoring; only the internal
research entry point enables phase centering.

The frozen synthetic sweep compares 840 cases across five pulse periods,
seven signed interval offsets, two outgoing and three incoming phases, and
four bounded overlap windows. It checks baseline acceptance retention and
unchanged score ordering, exact realized geometry reconstructed from the
output plan, by-design negative controls, accepted-versus-machine confidence,
explicit reset, and the known harmonic veto. The scalar example above was
verified locally. An additional deterministic 1,000-case scalar median versus
exhaustive integer-oracle comparison agreed in all cases (364 feasible intervals,
636 infeasible); this tests the scalar method, not the C# planner. Fast CI at
`ac0bd3609ff6e42b02b749859f785f27b1726cdc` passed:

| Frozen synthetic decisions | Count |
|---|---:|
| Tested configurations | 840 |
| Anchored planner admitted | 201 |
| Centered ablation admitted | 321 |
| Recovered configurations | 120 |
| Original decisions lost | 0 |
| Common decisions with improved heuristic score | 82 |

These are synthetic geometry controls, not 840 independent music examples.
The executable checks enforce the unchanged gates and actual overlap coordinates.
The standalone and integrated Playback checks also passed; native builds and
listening tests were not run. The local executor lacks a .NET SDK.

### Bounded archive replay

Use the existing Playback checks project, without decoding or copying any
original audio out of the report:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --automix-study /path/to/diagnostics.zip
```

The study invokes the same C# planner twice per directed pair at 2.5/4/6/8/12 s.
The input is a supported standalone track-report ZIP or a diagnostics ZIP
containing a single nested `analyzer/track-report.zip`. Only the v1 rhythm
summaries, confirmed beat coordinates and tempo sections are projected;
missing or weak grids remain in the denominator, invalid/ambiguous archives
are rejected rather than silently dropping tracks. Source identity is used
only to reject duplicates; results contain aggregate counts and metrics, not
track identities, names, private paths or audio. The report distinguishes
rescued/lost/common pairs, reason totals, mean/worst phase error and overlap.
A common accepted pair may have different overlap durations and matched-beat
counts under the two planners; aggregate mean phase errors are therefore
descriptive, not a paired same-beat ground-truth comparison.
It is not a full manifest or accepted-grid replay: missing key, loudness,
energy, onset evidence and meter are not fabricated; it does not simulate
PCM readiness or audible output. The historical export is readable at the
metadata/table level (14 summaries, 1,862 confirmed beat rows, 23 section
rows); no user report is committed or uploaded to CI. Direct/nested ZIP parity,
aggregate accounting and malformed-input tests passed at `ac0bd36`. The real
historical archive was not run through the C# tool in this environment.

Budget: at most 64 distinct tracks, 4,032 directed pairs, five windows, two
planner variants, and explicit archive/row limits. The study ends after
these fixed comparisons; no search over confidence, tempo or phase tolerances
and no tuning on the historical cohort. Synthetic fixtures are not
independent labeled musical examples. Production adoption remains blocked
until grouped, current-version independent and negative-control evidence
(including manually verified phase), real device resources, R15 executed
transition traces and audible results demonstrate improvement without new
false-positive transitions or unwanted overlap. Other signal representations,
OOD/ensemble research, and R17 final acceptance remain open.
