# Analyzer V2 development status

Audit source: `353053367ad0f5f72fdce1e61c69834b6a7e994d` (master after #360).
R01/R02: [architecture audit and baseline protocol](docs/analyzer-v2-r01-r02.md).
R02B/R03: [diagnostic regression and confidence audit](docs/analyzer-v2-r02b-r03.md).
R03/R04: [event reliability and candidate coverage](docs/analyzer-v2-r03-r04.md).
R05/R06: [tempo continuity and meter correctness](docs/analyzer-v2-r05-r06.md).
Production fixes are limited to phase evidence preservation and short ternary meter eligibility. No public API, physical cache schema or package version change; the derived meter revision is now 2.

| Stage | Status | Evidence / remaining acceptance |
|---|---|---|
| R01 | Static audit documented; runtime verification pending | Component map, data owners, consumers, overlap/risk and source SHA recorded; historical work distinguished. Native and integrated checks not executed locally. |
| R02 | Partial baseline measured | #361 merged; fast build succeeded. Fresh-on-export Windows and historical Android diagnostics scored separately, Windows generated-pack identity matched against synthetic references. Current-master independent corpus, repeated resource measurements, negative controls and frozen gates still pending. |
| R03 | Descriptive audit / independent calibration pending | Track and event-level score reliability, missed-reference accounting, and local spectral margin measured; whole-track and local candidate oracles kept separate. Missing independent validation, phase/meter/structure targets and acoustic support calibration. |
| R04 | Historical audit and fresh diagnostic coverage / acceptance pending | Prior TCN and hybrid deployment gates fail on some external domains; exact synthetic test shows existing DSP candidate coverage. No new TCN weights or deployment, no current-master quality/resource comparison on independent groups. |
| R05 | Correctness fix implemented; independent acceptance pending | Preserve unconfirmed estimates during section phase alignment; interval-level tempo-family and phase diagnostics. Current-revision replay and variable-tempo / swing validation pending. |
| R06 | Correctness fix implemented; independent acceptance pending | Admit five complete ternary bars and selectively refresh stale derived meter. Decompose downbeat misses; independent meter/phase acceptance and current-revision replay pending. |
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

Verification: #361 and prior #362 head c92ea4c passed fast CI. 29 available
Python tests and 1,000 prior-matcher equivalence cases passed locally. New C# checks await CI. The
Windows report and generated pack were replayed with per-event and candidate
metrics. Full RWC scoring suite and local .NET execution remain unavailable.
Next: R07/R08 tonality and structure. Keep R05/R06 acceptance open for
current-revision fresh exports, negative controls and independent grouped
validation before changing confidence or tempo-family selection thresholds.
