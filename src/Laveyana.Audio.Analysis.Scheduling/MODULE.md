# Laveyana.Audio.Analysis.Scheduling

Control-plane compute admission for audio preparation, analysis and auxiliary work.
Depends only on Catalog for track-source identity. No Playback, Storage, MAUI,
platform pressure probe or audio-render dependency. Existing LavPulse product license applies.

## Contract

- `TrackAnalysisSlots` owns the ordinary compute budget, one independent PCM preparation
  reserve, and an optional nonblocking helper. Scan, additional preparation, helper and
  auxiliary jobs share the ordinary budget. Preparation and priority bursts are bounded
  (three grants when ordinary work is eligible). A limit decrease drains admitted jobs,
  never cancels them; an increase admits waiting work immediately.
- `AcquireScanAsync`, `AcquirePreparationAsync` and `AcquireAuxiliaryAsync` return
  individually owned, idempotent disposable leases. If cancellation wins before admission
  the waiter is removed; if admission wins the caller must dispose the returned lease
  even if its token has since cancelled. `TryAcquireHelper` returns null when unavailable,
  never queues or bypasses waiting work. Dispose helper leases before publishing analysis.
  Do not hold an auxiliary lease across provider I/O or a nested compute admission.
- `ParallelismSnapshot` atomically returns the current limit and a task signalled only
  when it changes. `UsageSnapshot` reports active and waiting counts under the same gate.
  These control-plane leases allocate a small object; do not use them in a real-time PCM callback.
- `TrackOperationGates` serializes operations by normalized local path (Windows
  case-insensitive, otherwise ordinal), or reference identity for provider-only TrackFile.
  `AcquireScanAsync` combines gate and ordinary scan ownership without waiting for one
  resource while holding the other. The returned composite lease releases both.
- `ComputeBudgetController` owns the adaptive policy and scheduler. Acquire through
  `Slots`; change the controller's limit via `Configure` or `ObservePressure`, not directly
  through its scheduler. Caller supplies resolved ceiling, playback state and measured
  CPU percentage/audio pressure. Stale revision/cancelled observations are ignored and
  invalid observations reset evidence. Unknown CPU does not imply low load. Existing
  hysteresis, cooldown, idle restoration and manual-mode behavior are unchanged.
- `QueueTrackAnalysis` owns the lookahead snapshot, a sequential PCM-first
  worker, independent compact-analysis/PCM failure suppression and cancellation
  retry bounds. The caller observes the exact returned task and calls
  `TryAcknowledgeCompletion(task)` after it completes (including faults); premature
  or stale acknowledgments are rejected. `IsRunning` includes the pending
  acknowledgment, so background ownership is not lost between worker exit and
  the owner's next Update. Call Update again after acknowledgment. Readiness
  predicates must be nonblocking, thread-safe probes; work callbacks must publish
  readiness before completion. The lifetime token stops further admissions;
  actual I/O cancellation remains the responsibility of the supplied delegates.
  Progress runs on the worker, not a UI synchronization context.
- `AnalysisScanBatch` snapshots its input and accepts one run at a time.
  The supplied parallelism snapshot is atomic; a completed change signal requires
  a fresh snapshot. Increased limits admit queued items and decreases drain
  admitted work. Skip targets the active reference; Stop requests cancellation
  of all active work, and Dispose stops an active pass and retires its source
  after draining. Await RunAsync to observe completion; cancellation is
  cooperative. Presentation callbacks retain the caller's synchronization context
  and run serially outside registry locks. Size measurement is best effort.
  The existing Controls TrackScanBatch remains a compatibility facade.
- UI progress presentation, platform background services and pressure measurement,
  decoder and playback policies remain with the host. No change to public
  Playback/Controls signatures or persisted formats.

## Verification

`dotnet run --project tests/Laveyana.Audio.Analysis.Scheduling.Checks -c Release`

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

Standalone checks exercise the actual scheduler and controller without a Playback
reference: reserve, fairness, resizing, cancellation, stale/double disposal, path
aliases, provider identity, resource ordering and pressure hysteresis. Orchestration
checks cover snapshot ownership, lookahead horizons, cancellation retry bounds,
progress isolation, stale worker acknowledgment, concurrent batch admission,
disposal/drain and cancellation racing with retirement. Integrated
checks exercise real hashing, metadata, report export, PCM preparation and batch
consumers. Native acceptance remains separate.
