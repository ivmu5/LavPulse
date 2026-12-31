# Analyzer V2 development status

Audit source: `353053367ad0f5f72fdce1e61c69834b6a7e994d` (master after #360).
R01/R02: [architecture audit and baseline protocol](docs/analyzer-v2-r01-r02.md).
R02B/R03: [diagnostic regression and confidence audit](docs/analyzer-v2-r02b-r03.md).
R03/R04: [event reliability and candidate coverage](docs/analyzer-v2-r03-r04.md).
No production algorithm, public API, package/version or persisted data change.

| Stage | Status | Evidence / remaining acceptance |
|---|---|---|
| R01 | Static audit documented; runtime verification pending | Component map, data owners, consumers, overlap/risk and source SHA recorded; historical work distinguished. Native and integrated checks not executed locally. |
| R02 | Partial baseline measured | #361 merged; fast build succeeded. Fresh-on-export Windows and historical Android diagnostics scored separately, Windows generated-pack identity matched against synthetic references. Current-master independent corpus, repeated resource measurements, negative controls and frozen gates still pending. |
| R03 | Descriptive audit / independent calibration pending | Track and event-level score reliability, missed-reference accounting, and local spectral margin measured; whole-track and local candidate oracles kept separate. Missing independent validation, phase/meter/structure targets and acoustic support calibration. |
| R04 | Historical audit and fresh diagnostic coverage / acceptance pending | Prior TCN and hybrid deployment gates fail on some external domains; exact synthetic test shows existing DSP candidate coverage. No new TCN weights or deployment, no current-master quality/resource comparison on independent groups. |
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

Verification: #361 and the first #362 commit passed fast CI. 23 available
Python tests and 1,000 prior-matcher equivalence cases passed locally. The
Windows report and generated pack were replayed with per-event and candidate
metrics. Full RWC scoring suite and local .NET execution remain unavailable.
Next: R05/R06 targeted tempo family, continuity and missing downbeats, with
current-revision fresh exports, negative controls and independent grouped
validation before any runtime selection change.
