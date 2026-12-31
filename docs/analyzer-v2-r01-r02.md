# Analyzer V2: source audit and baseline protocol (R01–R02)

Source audit: `353053367ad0f5f72fdce1e61c69834b6a7e994d` (master after PR #360).
The algorithm sources below are unchanged by this PR. Do not equate this static
audit or the historical studies with a fresh measurement of that revision.

## R01 — ownership and data flow

All PCM analysis coordinates are 48,000 stereo frames/s. The renderer has no
reason to invoke new analysis, files or experimental models.

| Component (relative to src; Laveyana.Audio. prefix omitted unless stated) | Owner, output and consumer | Existing behavior / risk |
|---|---|---|
| Analysis.Encoded/`EncodedTrackAnalyzer.cs`, Playback/`Tracks/TrackPreparation.cs` | Portable decoder and offline staging; Playback adapter for prior public names, native hooks and cache lifecycle | Direct seekable input, owned staging cleanup and optional PCM preparation. Do not add a competing decoder or persistent store. Native formats need a host. |
| Analysis.Pipeline/`TrackWaveform.cs`, `LegacyTrackRhythmAnalyzer.cs` | Canonical single PCM pass, 100 Hz energy, reduced display waveform, spectral flux, key/loudness and profile; public TrackWaveform consumed by Playback and Storage | Production RhythmAnalyzer is called on 10 ms energy; fallback facade can convert reduced saved waveform (not equivalent to full PCM). Optional bounded key/loudness worker. Distinguish wall timing from CPU; producer can wait for helper. |
| Analysis.Rhythm/`TrackRhythmAnalyzer.cs` (RhythmAnalyzer) and partials | Main BPM/phase, local sections, confirmed and unconfirmed beats, windows, validity; pipeline and stored analysis | Already has local tempo, confidence, gaps, metric family selection, phase clocks and recovery. No evidence that it is uniformly correct for all genres. |
| `RhythmBandEvidence.cs`, `RhythmMetricHierarchy.cs`, `RhythmTempoPath.cs`, `RhythmTempoContinuity.cs` in Analysis.Rhythm | Periodicity and phase evidence, harmonic root/subdivision selection, tempo candidate path and continuity plus single-window recovery; main rhythm analyzer | Competing rates and over-correction are explicit risks; not separate beat-grid owners. Do not add a second production path before comparing evidence. |
| `RhythmGridRefinement.cs`, `RhythmPhaseClock.cs` in Analysis.Rhythm | Refine confirmed stable grids with octave evidence and phase clocks; validate output/fallback | PR #335 / Dec 17 refinement already adds bounded octave second opinion. Historical synthetic results exposed remaining half-time and variable-tempo cases; see [refinement evidence](BeatGridRefinement-20261217.md). |
| `RhythmSpectralFlux.cs`, `RhythmHypothesisAnalyzer.cs`, `RhythmHarmonicFamily.cs` in Analysis.Rhythm | Spectral attacks and local alternate pulse hypotheses attached to TrackBeatGrid; report/diagnostic consumers | Normal pipeline runs the spectral pass even without trace; family candidates and reference candidates are **not** replacement beats. Acoustic support is not independent annotation. Measure cost before removing or sharing evidence. |
| `RhythmAuditFlux.cs`, `RhythmJointDecoder.cs`, `RhythmEventClassifier.cs`, rhythm template partials, `TrackRhythmTrace.cs` | Separate 16 kHz FIR-derived audit bands on 100 Hz clock; baseline/joint/alternative paths, event roles and template paths only when trace requested | Distinct diagnostic feature resolution, not duplicate interchangeable FFTs. Role labels/observed flags are hypotheses. No production replacement or training; diagnostic time/memory separate. |
| `TrackBeatGrid.cs` in Analysis.Rhythm | Automatic result with confirmed BeatFrames, separate PredictedBeatFrames, beat estimates, sections, unconfirmed RhythmHypotheses; DeckView displays section BPM; WaveformDrawable uses actual beat positions; mix compatibility derives local tempo | Record arrays are mutable despite record syntax. Treat published collections as owned snapshots; no evidence of a universal effective-grid owner. R13 must resolve ownership, safe publication and legacy display semantics before changing consumers. Confidence is heuristic. |
| samples/LavPulse/Tracks/Reports/`ManualTapTempoAnalyzer.cs`, `ManualTapPasses.cs`, `AdaptiveGridAnalyzer.cs`, `TrackReportStore.cs` | Report-owned user taps/pass-local tempo and corrected regions; report retains OriginalGrid and Grid. MainPage.AnalysisDiagnostics.ShowAdaptiveGrid validates display version and total frames, passes display selection to both decks | Overlap replacement keeps earlier non-overlapping corrections; manual tempo is indicative, not frame-accurate truth. DeckView uses adaptive grid for display, existing automatic grid remains in waveform/cache. Preserve this distinction until R13. |
| Analysis.Tonality/`MusicalKeyAnalyzer.cs` | Streaming global/local major/minor estimation; Pipeline and TrackMusicProfile; DeckView and compatibility | Unknown local key explicit; no chord sequence, tuning compensation not default. Calibrate key and local evidence separately. |
| Analysis.MusicProfile/`TrackMusicProfileAnalyzer.cs`, `MixCompatibilityAnalyzer.cs`, `TrackMusicProfile.cs` | Profile derives meter hypotheses, relative energy and heuristic structure from existing rhythm/waveform; advisory compatibility uses tempo/key/energy. Pipeline facades forwarded from Playback | Meter pulses/bar are not notated time signature; energy relative not absolute, structure not semantic phrases. Unknown local harmony is not global fallback. Compatibility is not queue/automix integration. |
| Analysis.Loudness/`TrackLoudnessAnalyzer.cs`, `TrackLoudness.cs` | Integrated/short-term LUFS, LRA and sample peak, optional bounded gain in playback; pipeline/helper | No true peak or verified official signal compliance. Do not conflate level and relative energy. |
| tests/Laveyana.Audio.Playback.Checks/Checks/`RhythmTemporalObservations.cs`, `RhythmTemporalReplay.cs`, `RhythmSequenceGrid.cs`; tools/rhythm/rwc_sequence | Experimental FP32 TCN (8 inputs, 2 outputs, six dilations, 253-frame context) and guide-dependent sequence decoder. Invoked by explicit checks/replay CLI only | Weights external, no trained weights or default runtime activation. Linear/TCN and guide alternatives studied; no automatic promotion. |
| Storage/`TrackAnalysisStore.cs`, `TrackAnalysisManifest.cs`, samples/LavPulse/Tracks/Library/`LocalTrackStore.Analysis.cs` | `analysis-v13` content-keyed atomic result manifest, PCM reference and LastAnalysis. Host reconstructs missing profile, preserves appropriate PCM on explicit rescan | Separate profile versions, core result validation, optional bad profile removed. No general versioned feature cache. Old fallback cannot regenerate fine features; no cache invalidation or migration in R01/R02. |
| Caching module; Storage PCM store/cleanup queue; Playback | Raw canonical PCM16, prefetch and seek cursor; cache ownership/eviction and rendering remain with host and Playback | No new real-time callback allocations/I/O allowed. Ordinary scan differs from cache restore and diagnostic export. |
| Analysis.Scheduling/`TrackAnalysisSlots.cs`, `TrackOperationGates.cs`, `ComputeBudgetController.cs`, queue/scan batch | Compute reserve, ordinary budget, helper, cancellation, path/selection identity, bounded lookahead and resize; host pressure and UI outside module | Must not hold lease across I/O/unrelated admissions; parallel key worker budget, background pressure and underruns require actual device tests. |

### Already implemented, keep rather than re-create

- Module boundary audit (19 audio modules and 91 project references in the
  previous verified snapshot), forward compatibility and independent module checks.
- Variable-rate grid/section validity, local BPM, energy-gap suppression, metric
  ambiguity and bounded second opinion. Grid predictions are distinct from
  confirmed beats.
- Role-aware diagnostic paths, adaptive tap passes, key/energy/structure/meter
  hypotheses, loudness, advisory compatibility, cache and compute admission.
- Research pipelines for RWC grouping, one-to-one matching, phase residuals,
  continuity, local tempo, grouped bootstrap, calibration and offline TCN.
- Prior observations: [joint decoder](RhythmJointDecoder.md),
  [RWC beat study](rwc-beat-study.md), [TCN study](rwc-sequence-stage7.md),
  [native research replay](rhythm-temporal-inference.md),
  [phase/meter alternatives](rhythm-phase-meter-stage7.md),
  [profile](music-analysis-profile.ru.md). These describe different revisions
  and data; their figures are not a current production benchmark. The
  historical 71-track RWC test and previously scored GuitarSet are now known
  regression data, not a new independent holdout.

### Decisions and unresolved risks

Separate the source of each measurement: automatic confirmed grid, diagnostic
candidate, manual correction and reference annotation. Do not select candidates
using test annotations (oracle is only a candidate-pool ceiling). Reuse existing
FFT plans and metrics; investigate possible feature sharing only with paired
feature/quality/cost measurements. Existing documentation about mix ownership
in Tonality was stale and is corrected. R03 should address confidence semantics
only after a quantitative baseline is available. R05/R06 should prioritize
failure families found by measurements, not assume a new deep model or a new
meter engine. R12/R13 require immutable snapshots and compatible versioning;
no change to stored data or UI semantics here.

## R02 — repeatable evaluation, not measured acceptance

### Corpus and isolation

`tools/rhythm/baseline-corpus.example.json` is deliberately empty. Real media,
annotations, weights, report ZIPs, plans and results remain in an authorized
private directory outside the repository. No external audio is fetched.
Use the existing RWC partitioner to derive work/performer/hash groups for
RWC; namespace group identifiers across datasets and reconcile shared work,
artist, covers, edits, remixes, alternate takes and derived stimuli
**before** assigning partitions. A given audio SHA-256 occurs once. The validator
checks declared group identity and exact hashes, not perceptual duplicates;
review near duplicates and annotation provenance manually. Compare against all
previous inventories using repeated `--previous` arguments.

Use separate train, dev, known regression and sealed holdout. User taps and
previously evaluated examples are not independent reference truth. The
validator rejects exposed, manual/unknown, synthetic or previously inventoried
groups/audio as holdout; it cannot prove the declarations or completeness of
previous inventories. Do not run holdout using this development command; design
and freeze a separate acceptance procedure before releasing its labels.
Requested genres: DnB, Jungle, Breakbeat, Dubstep, House, Techno, Hip-Hop, Pop,
Rock, Jazz, live and synthetic. Missing genres and label coverage must remain
visible. No independent musical corpus or current device measurements were
available for this PR.

Each recording in the manifest has:
- `id`, globally stable `group`, `split`, primary `genre` (see GENRES), `dataset`,
  `source` (provenance and version), `rights_basis`, and explicit
  `previously_exposed` boolean.
- `audio_path`, `audio_sha256`, `annotation_path`, `annotation_sha256`
  (relative to the manifest or absolute, lowercase SHA-256).
- `annotation_origin`: independent / manual-taps / synthetic / unknown.
  `labels`: subset of beats, downbeats, tempo, tempo_changes, meter, key, structure.
- Full-track scoring annotations use JSON schema 1 with `sample_rate: 48000`,
  `total_frames`, `audio_sha256`, `coverage: "whole-track"`,
  strictly increasing integer `beat_frames` in that domain when beats are labeled;
  optional `downbeat_frames` (subset of beats) and `key`
  (`tonic` integer 0..11 C through B, `mode` "major" or "minor") when labeled.
  For R08 structure-labeled records, `structure_sections` is a nonempty
  full-track contiguous partition: objects with integer `start_frame`,
  exclusive `end_frame` and `label` (one of `intro`, `outro`, `build_up`,
  `breakdown`, `drop`, or null for unannotated semantic meaning). Boundaries
  at track endpoints are excluded. Boundary matching at 500/3000 ms and
  duration-weighted semantic coverage/accuracy are reported separately by
  annotation origin; single-section controls report false internal boundaries.
  Descriptive intensity kinds and Unknown are not semantic predictions.
  Empty beats are a labeled negative control, not a missing annotation.
  One to three beats are rejected in this full-series adapter. Sparse manual
  taps use the existing report replay; do not convert them to whole-track labels.
  Decoder-delay alignment is established independently with an explicit clock
  contract; never optimize offsets against holdout predictions.

### Fresh production baseline command

Use a clean checkout containing this harness and set the private manifest's
`source_revision` to the actual checkout SHA (not an older report SHA).
Record command, revision, dirty state, runtime, CPU/OS and environment.
Audit SHA above fixes algorithm state; the harness and manifest can evolve
independently. The exported declared revision is a claim, not a verified git
identity; compare it to assembly informational version and saved git log.

```sh
git rev-parse HEAD
git status --porcelain
dotnet --info
python3 tools/rhythm/baseline_corpus.py /private/corpus.json
python3 tools/rhythm/baseline_corpus.py /private/corpus.json --previous /private/known.json --plan regression > /private/plan.json
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --analysis-baseline /private/plan.json /private/run-01.json
python3 tools/rhythm/score_baseline.py /private/corpus.json /private/run-01.json > /private/scores-01.json
```

Omit `--previous` only if no prior inventory exists; include known replay groups
before admitting any sealed holdout. Plan verifies hashes for selected local
inputs and refuses holdout. Analyzer hashes the same open stream it consumes;
keep files immutable during evaluation. WAV, MP3 and Ogg/Vorbis are supported
portable inputs. No PCM cache, library write, encoded audio copy or model
activation. The offline checks runner writes an atomic new numerical JSON with
only IDs/hashes and automatic analysis, no audio/title/path/tags. Its failure
does not publish a completed result. The private plan contains absolute paths.

Run scorer and research suites in a separate Python 3.12 environment. Pin the
research versions already specified in `rwc-sequence-stage7.md` (NumPy 2.3.5,
SciPy 1.17, scikit-learn 1.8, mir_eval 0.8.2, Numba 0.63.1, PyTorch 2.9.1 CPU
where TCN is used); record exact installed versions/hashes in each experiment.
No new app dependencies. This environment's missing SDK/mir_eval prevents
fresh end-to-end execution. Old replay command remains:
`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --rhythm-report-fixed-window /private/report.zip`
(sparse tap regression only). RWC report preparation and offline comparisons:
see [existing study](rwc-beat-study.md). No RWC source corpus or fresh producer
is checked in.

### Metrics and initial gates

| Measure | Rule / baseline availability |
|---|---|
| Global BPM | Production reported BPM if HasBeatGrid; reference median inter-beat interval. Accuracy ±4%, absent estimate incorrect. Report strict, octave-only (1/2,1,2), and legacy metrical acc2 (also 1/3,3) separately. Grid-median BPM separately retained. |
| Beats | Whole-track one-to-one counts at fixed 20/30/50/70/100/180 ms; chronological maximum-cardinality on integer PCM frames with inclusive tolerance; primary 70 ms. Historical RWC seconds-domain matching remains unchanged. Macro and micro P/R/F1, missing grid counts as empty; no predictions/hypotheses in confirmed scores. Zero-reference negative controls report false confirmed beats separately. |
| Continuity | Existing mir_eval CMLc/CMLt/AMLc/AMLt with standard 5 s trim; full-track F1 is not trimmed. |
| Phase | Existing minimum-error maximum-cardinality matching at 70 ms; signed residual + means, absolute mean/median/P95/P99, denominator matched beats. Misses remain visible in F1. |
| Tempo locally | Existing ±4 s median window around 4 s centers, >=4 intervals, ±4% accuracy and coverage; mean absolute log2 error only paired valid windows. Local transition timing/drift metrics remain to implement with independent tempo-change labels. |
| Downbeats/key | Downbeats 70 ms macro/micro P/R/F1 on labeled nonempty downbeat references; zero-reference downbeat false positives separate. Exact global tonic/mode and coverage on labeled full-track cases, including key-only labels. No notation-level meter accuracy or local key ground truth yet. |
| Calibration | Existing offline sequence calibration with separate denominators. Production confidence reliability/coverage calibration and grouped validation are R03. |
| Performance | Fresh export elapsed, process CPU delta, process-wide managed allocation delta, lifetime peak working set and wall/audio RTF (time smaller is better), timing stages. Excludes artifact hashing/JSON write; per-track peak not inferable from cumulative RSS. Existing benchmark CSV contains percentiles, GC, RTF. Audio underruns on actual devices remain unmeasured; stress tool reports simulated deadline overruns, not device underruns. |

Report per-track and per-genre (equal weight per valid track; micro counts
also available); report exclusion reasons and all denominators. Record
independent labeled meter, transition/drift, local key, structure and
performance acceptance when available. Run at least three independent fresh
process repetitions per configuration, alternate before/after order, record
warm/cold policy, keep source/codec/hardware/runtime/threads fixed. Existing
`rwc_study.study.paired` uses group bootstrap (10,000 draws) for paired F1;
extend paired comparisons to future non-RWC corpus instead of treating
correlated variants as independent. Benchmark `analysis`, `analysis-memory`
and `stress` via [existing harness](../tools/benchmark/README.md); native
Windows and Android real playback acceptance is separate.

Before a future promotion, freeze candidate selection, annotation version,
split/group identities, seed, metrics and acceptance thresholds on development
data only. Preserve historical existing constraints as hypotheses: joint
decoder research required at least 60 independent annotated clips, bounded
scan cost and no additional device underruns; sequence study used +0.01
macro F1@70 ms, CMLc loss no more than .015, local tempo loss no more than .02
and any RWC collection F1 loss no more than .05. These gates are not yet
approved for current production corpus. At minimum no data loss, crashes,
invalid result or additional playback underruns; no quality trade-off without
measurement/review. Set final quantitative gates after baseline, before
opening holdout. A failed independent test stays a recorded regression
partition thereafter.

### Current verification and next

- Tests: standard-library corpus validation in fast CI; integrated portable
  replay smoke check exercises existing generated WAV, hash mismatch,
  holdout rejection, output ownership. Existing RWC aggregate gets additive
  strict octave-only/macro/P99 fields; historical keys unchanged.
- Local: corpus contract tests 5/5, Python syntax checks and an isolated
  NumPy calculation of existing aggregate passed. Full research tests
  and the new portable smoke check not executed locally (mir_eval and .NET SDK
  absent). No actual native/real-track metrics, paired intervals or independent
  test have been measured.
- R01 static architecture audit recorded. R02 infrastructure implemented;
  population of the corpus, actual baseline measurements, drift/transition
  and full meter/local key scoring, frozen gates and holdout acceptance remain.
  Continue R03 only against a measured baseline for its target area; research
  and preparation can proceed without changing production behavior.
