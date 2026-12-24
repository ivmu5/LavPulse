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
