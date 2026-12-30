# Analyzer V2 development status

Audit source: `353053367ad0f5f72fdce1e61c69834b6a7e994d` (master after #360).
R01/R02: [architecture audit and baseline protocol](docs/analyzer-v2-r01-r02.md).
No production algorithm, public API, package/version or persisted data change.

| Stage | Status | Evidence / remaining acceptance |
|---|---|---|
| R01 | Static audit documented; runtime verification pending | Component map, data owners, consumers, overlap/risk and source SHA recorded; historical work distinguished. Native and integrated checks not executed locally. |
| R02 | Implementation / blocked on fresh measurements | Manifest schema and validator, portable production exporter, full-reference scoring adapter and additive metrics implemented. Real corpus inventory and independent holdout not supplied, no measured fresh baseline/variance, full drift/transition/meter/local-key scoring or frozen production gates yet. |
| R03 | Not started | Confidence, separate calibration and coverage after target-area baseline. |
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

Verification: Python corpus contract tests passed; additive RWC aggregation
checked in isolation with NumPy. No local .NET SDK or mir_eval; C# and full
research suite execution pending. Do not use prior RWC or user tap figures
as the current baseline. Next: populate authorized regression/dev recordings
and run the documented fresh export/scoring, then establish actual baseline
metrics and selection limits before changing analyzer confidence or algorithms.
