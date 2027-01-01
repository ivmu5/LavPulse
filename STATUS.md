# Analyzer V2 development status

Audit source: `353053367ad0f5f72fdce1e61c69834b6a7e994d` (master after #360).
R01/R02: [architecture audit and baseline protocol](docs/analyzer-v2-r01-r02.md).
R02B/R03: [diagnostic regression and confidence audit](docs/analyzer-v2-r02b-r03.md).
R03/R04: [event reliability and candidate coverage](docs/analyzer-v2-r03-r04.md).
R05/R06: [tempo continuity and meter correctness](docs/analyzer-v2-r05-r06.md).
R07/R08: [tonality state and conservative structure](docs/analyzer-v2-r07-r08.md).
R09/R10: [energy normalization and analysis-depth measurement](docs/analyzer-v2-r09-r10.md).
R11/R12: [resource cancellation and cache recovery](docs/analyzer-v2-r11-r12.md).
R13/R14: [feedback ownership and presentation integration](docs/analyzer-v2-r13-r14.md).
R15: [intelligent automix diagnostic evidence](docs/analyzer-v2-r15.md).
R16: [preliminary transition coverage hypothesis](docs/analyzer-v2-r16.md).
R17: [acceptance inventory and render verification](docs/analyzer-v2-r17.md).
R17 follow-up: [read-ahead interruption and completion evidence](docs/analyzer-v2-r17-readiness.md).
Production fixes cover phase evidence, short ternary meter eligibility,
tonal state safety, coarse structure without invented semantic labels, duration-weighted energy, bounded worker teardown and independent profile recovery.
Meter and structure derived revisions are 2; energy derived revision is 3. Unknown is an additive enum
value preserving legacy numeric identities. Local loudness query and advisory delta are additive API. No package version or physical
cache schema change.

| Stage | Status | Evidence / remaining acceptance |
|---|---|---|
| R01 | Static audit documented; runtime verification pending | Component map, data owners, consumers, overlap/risk and source SHA recorded; historical work distinguished. Native and integrated checks not executed locally. |
| R02 | Partial baseline measured | #361 merged; fast build succeeded. Fresh-on-export Windows and historical Android diagnostics scored separately, Windows generated-pack identity matched against synthetic references. Current-master independent corpus, repeated resource measurements, negative controls and frozen gates still pending. |
| R03 | Descriptive audit / independent calibration pending | Track and event-level score reliability, missed-reference accounting, and local spectral margin measured; whole-track and local candidate oracles kept separate. Missing independent validation, phase/meter/structure targets and acoustic support calibration. |
| R04 | Historical audit and fresh diagnostic coverage / acceptance pending | Prior TCN and hybrid deployment gates fail on some external domains; exact synthetic test shows existing DSP candidate coverage. No new TCN weights or deployment, no current-master quality/resource comparison on independent groups. |
| R05 | Correctness fix implemented; independent acceptance pending | Preserve unconfirmed estimates during section phase alignment; interval-level tempo-family and phase diagnostics. Current-revision replay and variable-tempo / swing validation pending. |
| R06 | Correctness fix implemented; independent acceptance pending | Admit five complete ternary bars and selectively refresh stale derived meter. Decompose downbeat misses; independent meter/phase acceptance and current-revision replay pending. |
| R07 | Correctness fix implemented; independent acceptance pending | Non-mutating local snapshots, coherent cancellation at committed FFT-window boundaries. Prior anti-alias, detuning, silence and anti-phase tests passed CI; historical key coverage is descriptive, not accuracy. New tests / independent labels pending. |
| R08 | Conservative implementation and evaluation adapter; independent acceptance pending | Separate coarse intensity boundaries from unsupported semantic labels; selective structure refresh. Boundary and semantic metrics for full-track independent/synthetic labels; no self-similarity/novelty classifier promoted. |
| R09 | Correctness and advisory feature implemented; acceptance pending | Duration-weighted P90 energy; local short-term LUFS lookup, explicit delta separate from compatibility score; historical replay and C# regressions. Independent practical/quality verification pending. |
| R10 | Measurement and parity gate implemented; adaptive acceptance pending | Standard/diagnostic full-result parity, opt-in paired encoded benchmark; historical audit overhead measured. No new fast-accept gate or runtime threshold changes. |
| R11 | Cancellation fix implemented; device acceptance pending | Independent worker errors and disposal preserved when cancellation callbacks throw; bounded PCM-buffer drain. Historical Windows resource evidence is low-load only; new CI and high-load Windows/Android evaluation pending. |
| R12 | Compatibility/recovery fix implemented; device/fault acceptance pending | Recover readable profile features independently, invalidate dependent structure, preserve raw forward-version data when rebinding PCM, and recover core from incompatible optional JSON. Tests cover partial refresh, malformed data, rejected/cancelled rebind and host reuse. |
| R13 | Explicit acceptance lifecycle implemented; acceptance tests pending | Separate proposal, accepted snapshot/revision and source baseline; gesture-conflict rejection, atomic persistent selection, restoration, reset/clear and raw/effective tap preservation. Device validation pending. |
| R14 | Opt-in bounded beat-aware transition and presentation implemented; acceptance pending | Effective rhythm, native-head presentation, separately persisted intelligent tail alignment with strict phase/tempo gates and safe legacy fallback; local compatibility and coarse meter/intensity advisory; shared rhythm-evidence markers in track lists with bounded lazy manifest lookup and accepted-grid invalidation. No time stretching, phrase/vocal classifier or implicit quantized seek. Native and independent perceptual validation remain open. |
| R15 | Bounded transition decision tracing and numeric replay implemented; full acceptance pending | Actual aligned/fallback reason counts, opt-in 64-start history, archived numeric geometry and phase/tempo evidence, hashed export and bounded offline audit; no PCM/perceptual reconstruction. Broader analyzer replay and current-revision device/corpus validation remain open. |
| R16 | Bounded phase-fit ablation and archive projection replay implemented; independent acceptance pending | Historical 14-track endpoint screen; constrained L1 phase-fit alternative retains original candidate and tempo/phase/boundary/harmony gates, offline only. Scalar oracle 1,000/1,000; CI 840 synthetic configurations, anchored 201, centered 321, 120 recovered, 0 lost, 82 common score improvements; bounded archive replay tests passed; current-revision independent labels, device/perceptual checks and other representations remain open. |
| R17 | Readiness and completion follow-up implemented; independent and device acceptance blocked | Prior fast CI through f0f7a4b passed 13 frame-level cases and 2,600,034 frame comparisons; schema 2 adds observed-promotion/gap evidence with backward-compatible audit; 15 local Python tests passed. Fast CI at 2e9c662 passed all three gated read-ahead interruptions, intact 13 frame-level cases, archive and trace concurrency checks, and 100,000 start/completion pairs with 0 managed bytes. Current-version independent genre/negative controls, native Windows/Android, resource/listening evidence and full contract remain open. |

Verification: #361 and #362 through 666ff1e, and #363 through ac0bd36 (rhythm markers, R15 diagnostics and R16 research) passed fast CI, including
standalone rhythm, tonality, music profile and integrated Playback checks.
Earlier 29 Python tests and 1,000 matcher equivalence cases passed; R07/R08
12 focused Python tests passed. R15: 8 focused numeric archive audit tests passed. R15 C# checks passed at 23464a5. R16 research C# checks passed at ac0bd36. R17 frame-level C# checks passed at 6d03ba0; follow-up C# and Python fast CI passed at 2e9c662. Historical Windows
exports provide descriptive key coverage and intensity-region evidence.
Full RWC scoring suite and local .NET execution remain unavailable.
Next: collect fresh schema 2 diagnostic exports across matched user-selected windows and execute independent/device acceptance; run bounded R16 archive replay on current-revision grouped data. Keep R05–R14 independent acceptance open; collect current-revision fresh exports and grouped independent labels before tuning confidence thresholds or promoting new semantic classifiers.




