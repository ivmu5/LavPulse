# R11/R12 — resource cancellation and cache recovery

Base: `8f342fe30d7e982e57314e42c8c17e3030d3b5a2` (cumulative #362, fast build run 52975580102 passed). Bounded correctness pass: no changes to analysis thresholds, package release, physical cache schema or feature revisions.

## R11: bounded worker teardown

ParallelKeyAnalysis owns a dedicated consumer and four queued PCM blocks rented from ArrayPool. Its internal linked cancellation token can have synchronous callbacks that throw AggregateException. Previously the worker's Cancel could mask the original key/decoder exception, and a throwing Cancel in Dispose could skip CompleteAdding/Join and dispose resources while the worker was still using them. RequestStop now isolates callback exceptions (all callbacks are still invoked by Cancel); teardown joins the worker and drains queued PCM once. External callers cancelling their own token source still own their callbacks and any resulting exceptions; this fix concerns the internal worker/owner stop path. No new threads, additional PCM copies, or audio callback work.

Standalone pipeline checks add a throwing callback during worker fault (Join must expose the original exception) and throwing callback during disposal with an active consumer and all four queued blocks filled. Disposal must wait for worker exit; repeated disposal is harmless. Existing tests cover bounded producer wait, cancellation, source/worker failure and sequential/parallel parity.

Historical Windows diagnostics (117 samples): managed bytes median 13.068/max 34.743 MiB; working set median 283.117/max 373.656 MiB; private bytes max 319.543 MiB. Ordinary analysis budget 3–4 but sampled ordinary active <=1, no helper/preparation workers. In 22 render timing records, max reported p99 1.5 ms, max block 9.577 ms; no reported late blocks or PCM-starved reads. These are historical mostly low-load observations, not before/after benchmarks or evidence of parallel scalability. Windows/Android under load, temperature, queue starvation, memory and cancellation stress remain pending.

## R12: independently recover optional features

Previously a single invalid/future MusicProfile component caused the entire optional profile to be dropped on cache read or derivation. Validate each existing component at its own revision and interval contract. A failed component returns unknown/version zero, while valid independent arrays and loudness are retained without copying; structure is invalidated if energy is unreadable. A fully valid profile returns the original object. If a syntactically valid optional profile has a type incompatible with the current serializer, a read-only DOM fallback removes only that field from a temporary object before validating the core. No core repair or inference from malformed JSON, no future version interpreted as a known revision. If the optional profile cannot deserialize at all, its siblings cannot be recovered individually by this fallback; they remain on disk until explicit replacement.

Derive now consumes the same recovery contract rather than discarding all independent results. Compatible persisted meter/energy/structure, local keys and loudness can be refreshed selectively as before; no PCM decode required for derived features.

## R12: preserve forward data when PCM is regenerated

During playback preparation with reused saved analysis, the host previously serialized the whole current analysis including re-derived or missing profile features, potentially downgrading an unsupported future revision and erasing metadata. Rebind the PCM basename only under the existing host write gate, preserving the raw JSON fields of the stored manifest and its measured LastAnalysis. Require canonical owned PCM name and matching total frame count. Use existing same-directory atomic writer; failed/cancelled operations do not commit. The input file remains the caller's owned PCM. Unknown JSON is preserved structurally, not necessarily byte-identically.

Rebinding occurs on PCM regeneration/reuse, not on normal playback reads. The DOM path is an additional parse/serialization of an existing manifest, so measure allocation impact on large caches in R11 acceptance. It intentionally does not persist in-memory derived refreshes or erase unreadable future feature data; an explicit fresh analysis can replace the manifest. If the prior manifest is absent or not suitable for rebinding, the host retains its existing fallback to write the available analysis snapshot. This is not a multi-file transaction or protection from external writers that bypass the host write gate. Existing version cleanup, disk retention and PCM ownership policies are unchanged.

Storage regression fixtures cover component-level future/invalid versions, energy-to-structure invalidation, retained audio-derived features, read-only recovery, malformed optional type, frame identity, foreign name and cancellation rejections, atomic JSON rebind preserving unknown properties and measured run. Integrated LocalTrackStore test exercises future-revision recovery and reuse through the host path.

## Verification

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.Pipeline.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Analysis.MusicProfile.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Storage.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
```

Local .NET SDK not available; new C# tests await CI. Prior head passed fast checks. Historical resource statistics are descriptive. No process-kill/power-loss or native platform acceptance claimed. Keep R11/R12 acceptance open and proceed to R13/R14 effective BeatGrid ownership and integration.
