# R13/R14 — feedback ownership and presentation integration

Baseline: `767c889787ce41e7c84cd5efb0801689374a6e7c` (cumulative PR #362). R11/R12 fast CI run 52976840580 succeeded.

## Effective beat-grid ownership

The current release uses the analyzed waveform rhythm for audio transport, mix compatibility and automatic transitions. Manual taps remain diagnostic evidence with a separately derived, opt-in display proposal. Matching duration and proposal version alone were insufficient: a reanalysis could produce a different baseline of the same length and the old preview would replace the new display grid. Restoration now checks the actual baseline rhythm/onset evidence, including beat positions, tempo sections and confidence. Equal-content deserialized baselines remain supported. An append without a waveform cannot recompute the proposal, so the stale derived preview is cleared without discarding raw/effective taps or the display preference.

No automatic promotion of a preview into the playback grid is introduced. Persistent acceptance, accepted-grid revision/compatibility, atomic promotion and consumer/automix integration require separate design and device validation; they remain open under R13/R14. No new classifier or cache version.

## Output/deck synchronization

See [audio presentation delay](visual-delay-acceptance.md). Previously a missing estimate silently reused the manual calibration and each new single valid timestamp could immediately change the displayed clock. Increasing that delay could rewind deck history and stall the forward-only spectrum reader. Auto now falls back to native output time plus explicit correction, stabilizes route-specific estimates, and converges on changed compensation using actual output-clock progression. Existing immediate APIs remain compatible; transport and PCM are untouched. Capture/export diagnostics distinguish the effective compensation from manual configuration.

The historical Windows archive `LavPulse_Diagnostics_20261231_022802.zip` recorded a manual visual delay of 0 ms; it cannot establish the reproduced Auto symptom or actual device latency. No new acoustic or screen timing measurement is available.

## Verification

New C# regressions: stale same-duration preview, compatible serialized baseline, missing-waveform append, Auto fallback, median/outlier and timestamp outages, route switch/reset, gradual presentation delay with stalled output/short reports; queue-level no-rewind check. A separate Python model of the slew rule passed 100,000 randomized monotonic correction steps; this is not execution of the C# implementation. No local .NET SDK, so compilation and native validation are pending. Baseline CI success does not imply these new changes passed.
