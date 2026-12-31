# R13/R14 — feedback ownership and presentation integration

Baseline: `767c889787ce41e7c84cd5efb0801689374a6e7c` (cumulative PR #362). R11/R12 fast CI run 52976840580 succeeded.

## Effective beat-grid ownership

The current release uses the analyzed waveform rhythm for audio transport, mix compatibility and automatic transitions. Manual taps remain diagnostic evidence with a separately derived, opt-in display proposal. Matching duration and proposal version alone were insufficient: a reanalysis could produce a different baseline of the same length and the old preview would replace the new display grid. Restoration now checks the actual baseline rhythm/onset evidence, including beat positions, tempo sections and confidence. Equal-content deserialized baselines remain supported. An append without a waveform cannot recompute the proposal, so the stale derived preview is cleared without discarding raw/effective taps or the display preference.

## Explicit adoption follow-up

Baseline for this follow-up: `a8cd21fab1edc693a2cceb9358f42b69ade2d373`; fast CI run 52978652848 succeeded.

- The report stores a separate accepted snapshot, revision and UTC acceptance time. The old preview preference does not migrate to acceptance. New taps replace/recompute the proposal only; raw/effective taps survive acceptance, rejection and reset. Reset restores the machine grid, not a previous accepted revision; previous user gestures remain in tap history.
- Deck actions distinguish the working grid, preview, accept the exact displayed proposal and reset (including stale saved acceptance). A proposal replaced while the menu is open is rejected. Accepted publication follows atomic disk replacement; failed or canceled persistence leaves the old revision active. Clear reports removes accepted snapshots from all live prepared tracks.
- Restore uses content-addressed report identity and semantic baseline compatibility, before a prepared track becomes available for queue admission. A reanalysis with different evidence falls back to the machine grid without deleting the user's saved snapshot. Report failure does not block audio playback. Weak track registration is serialized by the report store, with no report references in audio render paths; decoder/resource gates are released before report I/O.
- CachedTrack exposes accepted/effective rhythm without changing Waveform.Rhythm or the analysis cache. Publication validates and copies externally owned arrays into a single atomically exchanged snapshot. Clipped inherited one-to-three-beat fragments are preserved; their matched counts are bounded by retained beats. They are not independent transition anchors.
- Deck waveform geometry, local BPM and feedback capture share the selected overlay; without a preview they use the effective accepted-or-machine grid. Machine downbeats are suppressed while an overlay is visible rather than making incompatible bar claims. Raw taps record the working rhythm at capture. Annotations export includes explicitly accepted snapshots even in annotations-only mode; the unaccepted prediction is omitted in that mode.
- Audited the real queue: its auto advance is a remaining-frame time crossfade, and seek is an exact PCM-frame operation. MixCompatibility is currently an advisory analysis API without a production queue consumer. There is no existing beat synchronization, quantized seek or phrase/vocal-aware planner to redirect to the accepted grid. Do not silently introduce tempo/pitch changes or alter the fallback. The follow-up establishes accepted ownership and visual integration; real beat-aware transition planning remains a separate R14 task.

New regressions cover explicit acceptance versus old preview preference, stale gesture, persisted revision/rollback, concurrent readers, independent copies, multiple prepared track instances, restart, reanalysis fallback, reset, report clear, exact seek and unchanged PCM during the existing automatic crossfade. New C# CI and physical device validation remain pending. No new classifier, physical cache schema or release version.

## Output/deck synchronization

See [audio presentation delay](visual-delay-acceptance.md). Previously a missing estimate silently reused the manual calibration and each new single valid timestamp could immediately change the displayed clock. Increasing that delay could rewind deck history and stall the forward-only spectrum reader. Auto now falls back to native output time plus explicit correction, stabilizes route-specific estimates, and converges on changed compensation using actual output-clock progression. Existing immediate APIs remain compatible; transport and PCM are untouched. Capture/export diagnostics distinguish the effective compensation from manual configuration.

The historical Windows archive `LavPulse_Diagnostics_20261231_022802.zip` recorded a manual visual delay of 0 ms; it cannot establish the reproduced Auto symptom or actual device latency. No new acoustic or screen timing measurement is available.

## Verification

New C# regressions: stale same-duration preview, compatible serialized baseline, missing-waveform append, Auto fallback, median/outlier and timestamp outages, route switch/reset, gradual presentation delay with stalled output/short reports; queue-level no-rewind check. A separate Python model of the slew rule passed 100,000 randomized monotonic correction steps; this is not execution of the C# implementation. No local .NET SDK, so compilation and native validation are pending. Baseline CI success does not imply these new changes passed.

