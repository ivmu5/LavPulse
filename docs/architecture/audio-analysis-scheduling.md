# Stage 15 — independent analysis scheduling

## 15A — shared compute budget and track admission

The application already separates compute scheduling from PCM processing. The existing
TrackAnalysisSlots, TrackOperationGates and AdaptiveComputeBudget are internal host
types. Their raw Acquire/Release pairs are unsafe as reusable public contracts:
a mismatched release can free another caller's ordinary or reserved lane.

- Introduce `Laveyana.Audio.Analysis.Scheduling` (net10.0, existing LavPulse license).
  Depend only on Catalog for TrackFile identity. No Playback, MAUI, decoder, Storage
  or device-specific dependency.
- Keep the existing scheduler's FIFO queues, three-request fairness bursts, one
  reserved preparation lane, shared ordinary budget, nonblocking helper admission,
  live limit changes, cancellation and diagnostic snapshots.
- Replace host-internal AcquireAsync/Release and TryAcquireHelper/ReleaseHelper
  with `AcquireScanAsync`, `AcquirePreparationAsync`, `AcquireAuxiliaryAsync`
  and `TryAcquireHelper` returning individually owned, idempotent disposable leases.
  Once admission wins, callers own the lease even if their token is cancelled.
  Keep lease scope identical to the existing host scopes; all these operations
  are control-plane work, not audio-render callbacks.
- Move TrackOperationGates and compose a scan lease without holding ordinary
  capacity while waiting for a busy track or holding a track gate while waiting
  for ordinary capacity. Preserve normalized local paths, Windows comparison,
  reference identity for provider-only files and cancelled-entry cleanup.
- Move the pure AdaptiveComputeBudget policy and the controller that coordinates
  configuration, revision-checked pressure samples, demand and scheduler limit.
  Preserve existing thresholds, hysteresis, cooldown and demand behavior.
  Host retains CPU/audio measurements, settings limits and lifetime cancellation.
- Keep queue lookahead, UI progress and scan-batch orchestration in the host for
  stage 15B; their task lifecycle and callback contracts need a separate audit.
- This is an internal source migration only; public Playback types, persisted
  settings, PCM and analysis formats are unchanged. Rollback requires no data
  migration. No versions, license changes or release publication.

Acceptance: autonomous checks for reserve, FIFO and starvation bounds, shared
budget, live resizing, cancellation, idempotent lease releases, track aliases,
resource ordering, adaptive pressure and stale sample rejection. Existing
integrated checks must continue verifying import hashing, tags, report export,
analysis and scan-batch consumers. Native acceptance remains separate.

## 15B — batch and queue orchestration

Audit: the queue worker uses an unqualified Finish handshake, which can clear a
newer or still-running worker. The observer may also finish synchronously before
the host publishes its observation task. TrackScanBatch lives in Controls but
does not use UI types; its mutable active list and cancellation-source disposal
are not safe against concurrent Skip/Stop/Run/Dispose.

- Move the two orchestration engines into the existing Scheduling assembly
  (no new dependency). The queue's public contract owns a copied snapshot,
  returns the exact worker task on admission, and requires acknowledgment of
  that completed task before another worker can be admitted. Reject premature
  and stale acknowledgments. Keep platform background ownership in MainPage,
  including its current pause/resume behavior; publish the observer before it
  can acknowledge or start a replacement worker.
- Preserve sequential PCM-first lookahead, distinct compact-analysis failures,
  bounded cancellation retries, isolated progress errors and the 100 ms
  inter-work gap. Require each worker callback to publish readiness before it
  completes. Host retains cancellation of its actual I/O and lifetime management.
- Extract the batch as AnalysisScanBatch, with typed result/outcome and the same
  callback semantics, including captured synchronization context for presentation
  callbacks. Snapshot input; reject overlapping runs. Serialize active-registry
  mutation; cancel outside locks and protect each CTS from concurrent retirement.
  Dispose requests cancellation and defers source retirement until the active
  run drains; callers still await RunAsync for completion. Keep dynamic budget
  wakeups, no cancellation on limit reduction, skip vs stop vs failure, timing
  and best-effort storage measurement.
- Retain the public Controls TrackScanBatch, TrackScanResult and TrackScanOutcome
  signatures through a thin compatibility facade, so existing UI and consumers
  need no API migration. MainPage binds the queue engine with an explicit
  completion handshake; storage, decoding, UI and platform background services
  stay outside the module. No persisted data, versions, license or release changes.
- Standalone scheduling tests cover both engines, task ownership, reentrancy,
  queue pause/resume and batch concurrency/cancellation/drain. Keep consumer
  checks for the Controls facade, real queue lookahead and storage integration.
  Native acceptance is separate.
