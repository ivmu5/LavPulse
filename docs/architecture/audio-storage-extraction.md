# Stage 14 — storage extraction plan

## Decision before implementation

LocalTrackStore currently owns imported originals, queue/library persistence, catalog/metadata JSON, analysis validation and reconstruction, PCM lifecycle and reports. The first three filesystem mechanisms are independent of playback, but the analysis partial still calls Playback-specific waveform, preparation and cache APIs. Moving the complete class now would either couple the new storage library to the whole player or require a breaking analysis-contract change without an identified consumer need.

## 14A — independent filesystem storage

- Introduce `Laveyana.Audio.Storage` (net10.0, existing product license, not a published package). Depend on Catalog for lazy TrackFile sources, not Playback or MAUI.
- Extract content-addressed import into `ContentAddressedMediaStore.CopyAsync`: preserve original SHA-256 IDs, canonical extensions, deduplication, streaming and custom seekable copies, compute admission, cancellation and temporary cleanup.
- Extract source-generated typed JSON file I/O into `AtomicJsonFile.ReadAsync<T>/WriteAsync<T>`, preserving the existing missing/corrupt read policy, cancellation, same-directory replacement and disk flush.
- Extract verified offline library transfers into `LibraryStorageTransfer`. Preserve the existing transfer marker and queue-last order, resumability and non-destructive source semantics. Keep the product-specific root selection in the application.
- Application LocalTrackStore delegates to the new services. Keep queue/catalog/analysis/PCM layouts exactly as before; no persisted data migration, API break, extra runtime copying or platform dependency.
- Add standalone checks using only Storage and its dependencies; run existing real LocalTrackStore tests in the integrated Playback runner.

## 14B — remaining storage boundary

Audit the stored queue and catalog state together with ownership and concurrency invariants; move queue, catalog snapshots and persistence behind explicit typed contracts. Keep analysis reconstruction and PCM admission in the host until reusable analysis contracts can replace Playback-specific APIs. If a breaking contract is necessary, record the old-to-new mapping, dependencies, persistence compatibility and rollback plan before editing. Do not broaden public surface by making all player internals public.

## Acceptance

Verify module dependency graph, standalone and integrated checks, cancellation and failure cleanup, format/byte identity, duplicate and resumed import, and source survival during offline transfers. Native Windows/Android acceptance is separate from the fast runner. Do not publish a release or change version/license.
