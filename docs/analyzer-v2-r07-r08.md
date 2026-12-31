# R07/R08 — tonality state and conservative structure

Base: `16e974c932d5156bab3f5ed2465f68411766e94d` (cumulative #362, build run 52937548108 succeeded including all standalone analysis modules and Playback checks; native builds and release skipped). Scope is deterministic correctness and evaluation, not promotion of unvalidated acoustic thresholds or classifiers.

## R07: tonality

The current streaming DSP already has an anti-alias filter, packed-stereo anti-phase handling, optional tuning compensation, major/minor estimation, global and local estimators, and abstention. Existing synthetic detuning (±39/42 cents), silence, stereo, chunking and alias tests ran in base CI. No evidence justifies changing the default tuning policy or confidence thresholds.

Two state invariants were not protected:

- Inspecting a partial local timeline via FinishLocal mutated the accumulated local window, so later input could be split at the inspection point. Now partial groups are snapshotted without changing state; full groups retain their original 12-window boundaries. Terminal results and JSON are unchanged.
- Cancellation at a completed FFT input buffer previously threw before resetting the full-buffer index. Now observe cancellation after committing that bounded window and restoring a valid next-window state. Cancellation is not transactional; production still discards interrupted estimators (consumed-prefix length is not returned). A call cancelled before input changes nothing. No deterministic mid-window cancellation injection was added.

Regression: an 8-window snapshot followed by four additional complete windows must yield the same 12-window local result as the uninterrupted stream. Global result and prior snapshots must remain unchanged. No local-key cache revision or public result change is needed.

Historical Windows fresh export: 14 tracks, global estimate present 14/14; 124 contiguous local sections, 76 with a key. Known local duration 27,820,032 of 40,914,031 frames (67.996% micro, 66.639% track macro); all tracks had some local estimate. Local emitted confidence range approximately .0615–.7848. Coverage and confidence are descriptive, not evidence that the tonic/mode is correct. Independent labeled audio, changing keys, tuning and noise controls remain required.

## R08: boundaries without invented semantics

The old fallback labeled the first/last weak intensity bins Intro/Outro, a rising three-bin shape BuildUp, and low bins Breakdown. Relative intensity alone cannot establish those musical roles. The new fallback separates intensity regions from semantic labels:

- Preserve contiguous magnitude regions using existing low/medium/high thresholds (.035/.38/.76); do not infer a phrase from position or neighboring intensity.
- Use HighEnergy as a relative descriptor and Silence only for zero measured energy with no bass/attack evidence. Other regions receive Unknown; two adjacent Unknown regions may deliberately retain a magnitude boundary. Gaps remain unrepresented. Duration-weighted mean and cancellation checkpoints are retained.
- Retain all previous enum numeric values and append Unknown (7). Derived structure revision 2 selectively refreshes revision 1 from valid cached energy, preserving meter, energy, local keys and loudness. No PCM decode or destructive migration required. Older binaries may reject the new revision/value; no public package version bump. The report heading and both README descriptions reflect the new meaning.

This remains a coarse waveform-derived segmentation, not self-similarity, a beat-synchronous phrase detector, or an intro/drop classifier. Exact magnitude-only fixtures verify boundary retention, adjacency, short tail weighting, gaps, nonzero evidence at low energy, cache reuse, legacy enum values and serialization.

Historical report (same 14-track Windows export, 852.376 s of energy coverage) contains 28 structure regions: 15 HighEnergy, 4 Steady, 4 Silence and 5 Intro/Outro/BuildUp. A local offline replay of the new region rules on the exported energy CSV yields 26 regions: 15 HighEnergy (827.912 s), 11 Unknown (24.464 s), zero Silence. This is a descriptive replay, not execution of changed C# or independent semantic ground truth. Removing unsupported labels is conservative; these counts do not measure boundary or phrase accuracy.

## Evaluation adapter

The baseline manifest already accepted the structure label but the scorer silently skipped structure-only recordings. It now consumes an explicit full-track `structure_sections` partition in schema-1 annotations (see R01/R02 protocol). Report internal boundary one-to-one counts and micro precision/recall/F1 at fixed diagnostic tolerances of 500 and 3000 ms, with single-section negative controls accounted separately. Report duration-weighted semantic coverage, accuracy including abstentions, conditional accuracy, and predictions on unlabeled reference spans separately. Endpoint matches do not inflate scores; unknown reference labels are not treated as incorrect predictions. Synthetic and independent annotation origins are separate. Structure/key-only scoring no longer imports the RWC research stack.

## Verification and remaining acceptance

```sh
PYTHONPATH=tools/rhythm python -m unittest test_structure_metrics test_baseline_corpus \
  test_score_baseline.FreshBaselineTests.test_key_only_annotation_does_not_require_beats \
  test_score_baseline.FreshBaselineTests.test_structure_only_annotation_does_not_require_rhythm_labels \
  test_score_baseline.FreshBaselineTests.test_mismatched_results_rejected
dotnet run --project tests/Laveyana.Audio.Analysis.Tonality.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Analysis.MusicProfile.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
```

12 focused Python tests passed locally, including overlap, unknown/missing estimates, one-to-one boundaries, negative controls, malformed partitions and the structure-only scorer integration. Full beat/RWC replay depends on the unavailable research stack (mir_eval etc.) and new C# tests need CI; no local .NET SDK. Neither R07 nor R08 is independently accepted. Independent full-track/local key labels, semantic boundary/role labels, fresh exports and resource acceptance remain open. No new classifier or evidence threshold was tuned on the exposed generated pack. Continue R09/R10 while preserving these gates.
