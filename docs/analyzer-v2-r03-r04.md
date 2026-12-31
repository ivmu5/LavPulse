# R03/R04 — local evidence and DSP candidate coverage

Base: master `60b70f89d131f5427ff8abd2b3c9cece1d34dc9c`, plus #362 initial
head `e5f95c7a4478325023c22e638633d9229d5811cd` (fast CI succeeded).
The measured source is the same older Windows fresh-on-export analyzer
`2bcc26b7932c5958df884d2118f94b148efc9cc8`, not a new execution of master.
The bounded investigation compares the already-exported candidates and checks
prior TCN experiments. No training, parameter search, production selection,
media publication, weight distribution or version changes.

## R03: confidence of emitted events versus coverage

The baseline scorer and exact synthetic replay now report separate event-level
confidence bins for confirmed beats and all predicted beats (which include
confirmed beats), at 20 and 70 ms. Meter-section confidence is reported for
emitted downbeats as a shared section score, not a local probability. The
existing track-level downbeat F1 outcome still has no separate track score.
All matching uses the same maximum-cardinality, minimum-error one-to-one
assignment **before** binning. Thus a reference cannot be credited to multiple
score bins. Each prediction is one observation; missed references are counted
separately. Negative controls count false events, not false label-free misses.
The previously computed windows, hypotheses and analysis status are now included
in the portable fresh baseline export; this is an additive research-only schema
change. The existing playback and storage contracts are unchanged.

Run from repository root with the private, previously generated MP3 pack:

```sh
python tools/rhythm/synthetic_report_regression.py /private/pack.zip /private/report.zip --offset-source-samples 1105 --verify-mp3-clock
```

All 14 positive recordings match by encoded SHA-256. The negative control
remains absent. Both raw and metadata-offset results are emitted; 1,105 source
samples correspond to 25.057 ms at 44.1 kHz. Packet metadata is not proof of
waveform alignment. The following figures are conditional on that fixed offset.

| Emitted event, 70 ms | Predictions | Correct | Missed reference | Micro precision | Micro recall |
|---|---:|---:|---:|---:|---:|
| Confirmed beat | 1862 | 1723 | 289 | .9253 | .8564 |
| All predicted beat | 1886 | 1726 | 286 | .9152 | .8579 |
| Downbeat | 282 | 271 | 241 | .9610 | .5293 |

Of 374 confirmed beats with local score at least .8, 355 match at 70 ms
and 352 at 20 ms after the fixed offset (only 24 at 20 ms without offset).
A high event score is not a calibrated probability. Promoting every
unverified prediction adds 24 events for just three extra matches at 70 ms
on this corpus; do not promote them. Downbeat micro precision is high, but
coverage is low: 241 of 512 annotated bar starts are missing. Of 203 emitted
downbeats with meter-section score at least .8, 202 match; confidence in
emitted events is not confidence in completeness. These correlated events
from 14 exposed recordings do not establish independent reliability.

## R04: existing DSP alternatives, not another analyzer

```sh
python tools/rhythm/synthetic_candidate_oracle.py /private/pack.zip /private/report.zip --offset-source-samples 1105 --verify-mp3-clock
```

The evaluator reads full-grid named and metric/refined-metric candidates from the
existing diagnostics; local windows are NOT merged into a track grid. There
are 723 nonempty grid entries, 577 distinct grids counted per track after exact
deduplication, and 248 paths in each metric family. Missing or empty named
candidates are reported separately and compared only on paired nonempty tracks.
The oracle is the **retrospective** maximum F1 at 70 ms per recording, not an
automatic selection policy. The 20 ms and phase metrics belong to that same
selected candidate, not another reference-optimized choice.

| Whole-track method | Raw macro F1@70 | Fixed-offset F1@70 | Fixed-offset F1@20 |
|---|---:|---:|---:|
| Confirmed | .8489 | .8558 | .8071 |
| Named-grid oracle including confirmed | .9208 | .9348 | .8687 |
| Full-grid oracle including metric families | .9644 | .9824 | .9212 |

Four confirmed tracks were below .8 at 70 ms. The full-grid oracle recovers
all four, and improves five tracks overall. Winner source counts: confirmed
9, audit baseline 1, metric family 3, refined metric family 1. Strict
grid-median tempo (±4%) and high F1 were observed in 10/14 confirmed grids,
13/14 oracle grids; median tempo is only a summary for variable tracks.
Two confirmed octave errors are recoverable in the existing pool.
Raw F1@20 of the full-grid oracle is .1885 (worse than .3095 confirmed).
On the offset variant, phase P99 grows from 53.16 to 66.89 ms despite the
higher F1@70; matched beat count rises from 1723 to 1969. Do not select or
evaluate solely by F1. No production path is replaced by the oracle.

## R03: local spectral hypothesis margin

The same export contains 568 local hypotheses in 73 windows. These are
independently scored within their exclusive start/end frames; reference
windows with fewer than four beats are excluded. Compare the existing
`IsLocalPreferred` spectral winner to the other non-family-only candidates.
The difference between its raw score and next raw score is the margin.
Family-only candidates and global path scores are not mixed into this ranking.

| Raw spectral score gap | Windows | Existing local winner F1@70 | Local oracle F1@70 | Windows with alternate gain ≥.05 |
|---|---:|---:|---:|---:|
| [0, .02) | 40 | .5764 | .9876 | 38 |
| [.02, .05) | 20 | .6663 | .9855 | 12 |
| [.05, .1) | 13 | .7485 | .8948 | 4 |
| [.1, 1] | 0 | — | — | 0 |

This fixed-offset comparison supports investigating ambiguity-aware ranking.
The bins are only reporting conventions, not a frozen abstention rule. Windows
are correlated, the reference-based local oracle may not form a coherent path,
and even larger margins in this sample do not guarantee correctness.

## R04: TCN audit and deployment decision

Existing repository research already compares model/guide, independent tempo
hypotheses, phase regularization, repair-only and adaptive routing:

- [Sequence study](rwc-sequence-stage7.md): prior 4,730-parameter TCN on known
  RWC regression improves Joint F1@70 .6207 → .6788, but CMLc falls
  .3664 → .3591. GuitarSet gain interval includes zero. Prior phase refinements
  fail frozen criteria; domain results differ.
- [Adaptive selection](rhythm-adaptive-stage7.md): adaptive RWC regression
  .6782 F1 and .4252 CMLc, TCN invoked for 27/71; Candombe .8496 → .4818 F1
  and .7599 → .1063 CMLc, Ballroom also loses relative to Joint. Repair and
  safety gates did not establish general deployment safety.
- [Phase/meter/tempo guide](rhythm-phase-meter-stage7.md): expanded retrospective
  pool improves the ceiling, but automatic phase ranker, meter decoder and
  local tempo gate fail development criteria.
- [Native inference](rhythm-temporal-inference.md): prior Linux x64 decoder
  pooling reduces median allocation from 497,080 B to 39,688 B and median
  decode time 2.90 → 2.75 ms; excludes inference/file I/O. Mobile and AOT
  end-to-end budgets are still unmeasured.
- [Observation robustness](rhythm-observation-robustness.md): coefficient
  quantization restores FP32, not a hardware INT8 kernel; trial training
  improvements did not qualify a network for release.

Retain default DSP path. The historical negative results and current candidate
coverage justify work on selection/phase/coverage before another TCN.
Existing model tooling trains locally; no checkpoint is shipped in this PR.
No approved weight license/rights inventory, fresh training reproduction,
current-device CPU/GPU/thermal comparison or independent acceptance obtained.
Accordingly R04 is partial, not declared accepted.

## Verification and next gate

23 local tests pass (corpus, confidence, event matching, sparse/synthetic replay,
candidate inventory and margin). 1,000 deterministic randomized cases return
identical signed residuals to the previous matcher. Real private Windows pack
replay and oracle completed with 14/14 packet checks. The additive C# research
export will be checked by fast CI; no local .NET SDK or mir_eval.
Do not freeze a production threshold using this previously exposed sample.
Next R05 and R06: measure temporal-family ambiguity, local tempo/phase
continuity and missing bar starts on fresh production exports. Keep frozen
independent groups, negative controls and measured quality/resource criteria
as acceptance prerequisites.
