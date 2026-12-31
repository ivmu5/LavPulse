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
