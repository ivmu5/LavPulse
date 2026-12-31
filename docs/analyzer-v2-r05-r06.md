# R05/R06 — tempo continuity and meter correctness

Base: `c92ea4cb3d594777cfa438a7fe8aff09a795bdf9` (cumulative #362, fast CI passed before this change). This is a bounded correctness pass, not an accuracy acceptance or a new release.

## Production changes

- AlignSectionPhases evaluates confirmed beats only but previously replaced the entire region, losing unconfirmed predictions. Preserve the unconfirmed lane in sorted replacements without promoting predictions. Reject a replacement with an exact coordinate collision. No copy of the replacement is needed when there are no unconfirmed predictions. No change to confidence or tempo-selection policy, public result contracts, or the real-time playback path. Fresh analysis is needed to recover predictions lost in an existing cache.
- Meter inference required five complete bars yet excluded sections shorter than 16 beats before considering meter. A 15-beat section now qualifies for the ternary hypothesis; a 14-beat section does not. Four-pulse eligibility remains 20 beats. Accent and ambiguity thresholds are unchanged.
- Meter derived revision 2 selectively refreshes old meter from the saved waveform and rhythm; revision 1 remains readable. Keep valid energy, structure, local keys and loudness. No physical serialization format or package version bump; no PCM decode or destructive migration is required for this refresh. Older binaries may reject the future derived revision.

Standalone checks cover strict ordering, uncertainty and collision handling; an unchanged replacement when no uncertainty is present; five complete ternary bars, a partial fifth bar, ambiguous phases, and selective re-derivation. They need .NET CI execution.

## Historical diagnostic evidence

Replay of the existing Windows fresh-on-export diagnostic cohort on the 14 positive tracks in the generated MP3 pack, matched by SHA-256. The independently verified packet clock offset is 1105 native 44.1 kHz samples (14/14 known). The tool retains both raw and fixed-offset results; the table uses the fixed clock, 70 ms tolerance, one-to-one matching and complete downbeat references. No new audio or user diagnostic material is committed.

| Downbeat reference coverage | Count |
|---|---:|
| Matched | 271 |
| Missing confirmed beat | 42 |
| Confirmed beat, no downbeats emitted in region | 188 |
| Emitted region, phase or timing miss | 11 |
| Unknown region | 0 |
| Total | 512 |

The 188 misses without emitted downbeats are not proof that the meter should have been guessed. Separate replay of the existing accent gate on these historical sections reproduced the exported downbeats: weak accents and competing hypotheses explain most abstentions. Avoid reducing confidence gates to fit this known synthetic set.

The existing interval-state diagnostics (17.5% relative tempo tolerance; phase tolerance min(70 ms, 17.5% of reference period)) partition 834.01 seconds of reference interval domain. Correct 614.94 s; half-tempo 123.76 s; double-tempo 30.53 s; other-tempo 58.64 s; phase-error 4.19 s; missing 1.96 s; offbeat/third/triple-tempo 0 s. One phase episode, zero boundary jumps. The missing state is based on available bracketing predictions; gaps may also fall under other-tempo. This time-based measurement is not a beat-event F1 score.

## Reproduction and limits

```sh
python tools/rhythm/synthetic_report_regression.py PACK.zip REPORT.zip --offset-source-samples 1105 --verify-mp3-clock
dotnet run --project tests/Laveyana.Audio.Analysis.Rhythm.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Analysis.MusicProfile.Checks -c Release
```

The Python coverage and interval diagnostics are additive, aggregate-only, and independent of runtime selection. The local Python regression suite passed (29 tests). No local .NET SDK; new C# checks await CI. Historical scores do not establish improvement in the changed analyzer. Current-revision fresh exports, independent tempo/meter families (including variable tempo, swing, breakbeat and ternary), negative controls, resource checks and grouped acceptance remain required before any threshold or runtime candidate-selection change. Continue R07/R08 while preserving these gates.
