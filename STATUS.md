# Analyzer V2 development status

Audit source: `353053367ad0f5f72fdce1e61c69834b6a7e994d` (master after #360).
R01/R02: [architecture audit and baseline protocol](docs/analyzer-v2-r01-r02.md).
R02B/R03: [diagnostic regression and confidence audit](docs/analyzer-v2-r02b-r03.md).
No production algorithm, public API, package/version or persisted data change.

| Stage | Status | Evidence / remaining acceptance |
|---|---|---|
| R01 | Static audit documented; runtime verification pending | Component map, data owners, consumers, overlap/risk and source SHA recorded; historical work distinguished. Native and integrated checks not executed locally. |
| R02 | Partial baseline measured | #361 merged; fast build succeeded. Fresh-on-export Windows and historical Android diagnostics scored separately, Windows generated-pack identity matched against synthetic references. Current-master independent corpus, repeated resource measurements, negative controls and frozen gates still pending. |
| R03 | Descriptive audit implemented; calibration pending | Fixed-bin confidence audit of separate targets with missing-score accounting; input provenance separated. Sparse taps are only a proxy, synthetic regression is previously exposed. No production probability mapping, hypothesis selection or threshold change. |
| R04 | Not started | DSP / alternatives to TCN. |
| R05 | Not started | Variable tempo / BeatGrid. |
| R06 | Not started | Meter / downbeat. |
| R07 | Not started | Tonality. |
| R08 | Not started | Phrases and structure. |
| R09 | Not started | Energy and profile. |
| R10 | Not started | Adaptive depth. |
| R11 | Not started | Resources. |
| R12 | Not started | Cache and versions. |
| R13 | Not started | Feedback and effective grid ownership. |
| R14 | Not started | Integration / automix. |
| R15 | Not started | Diagnostics. |
| R16 | Not started | Bounded independent research. |
| R17 | Not started | Final acceptance. |

Verification: #361 fast CI passed. Corpus, confidence and diagnostic report tests
passed locally; both user archives replayed. Full RWC scoring suite and local .NET
execution remain unavailable. Next: repeat fresh export on current master,
include the missing negative control, and obtain independently annotated dev
and holdout groups; investigate octave/phase/downbeat errors without fitting
or promoting on the exposed regression pack.
