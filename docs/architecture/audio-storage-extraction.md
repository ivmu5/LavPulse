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

### 14B1 — queue and library membership

- Move the four internal manifest records (StoredTrack, StoredFolder, StoredLibraryTrack, StoredQueue) to the Storage namespace and retain their JSON property names, order and optional Library field. None was a public application API.
- Introduce QueueLibraryStore rooted at the existing library directory. It owns queue.json, canonical media resolution, membership locking, deferred snapshots, folder projections, and legacy queue-only restoration. Return a typed restoration result including the resolved current instance, resolved membership files and an explicit PCM-pruning authorization flag; do not touch PCM or analysis files here.
- LocalTrackStore delegates to the new service, retaining analysis indexing, startup cache recovery and the host's ordered write scheduling. Snapshot arrays exposed to consumers must not alias mutable store state. Deferred writes capture the membership list and caller's queue at scheduling time, but serialize on invocation.
- Keep catalog and display-metadata persistence intact for this increment. Their extraction (14B2) will reuse the canonical media ownership/path helpers added here, with serialized catalog edits and persist-before-publish retained.
- No public Playback API or persisted format change. A rollback to 14A can consume queue.json written by 14B1. Standalone checks will cover legacy JSON, malformed/missing entries, empty versus unknown queue, missing current, alias/folder identity, cached listing, deferred capture and mutation isolation; run existing integrated checks for PCM and catalog behavior.

### 14B2 — catalog and display metadata

- Add `TrackCatalogStore` over the existing `QueueLibraryStore` root. Storage owns the two source-generated JSON contracts, the validated catalog index and legacy display overrides. Reuse the media ownership rules, library projection and atomic JSON writes. Catalog continues to own catalog rules and pure projections. LavPulse adapts editor requests and labels and coordinates derived analysis and PCM cleanup.
- Keep `catalog-v1.json` and `metadata-v1/<media-key>.json` in place with their existing schemas and structured-catalog precedence over legacy overrides. Loading a missing catalog starts at an empty snapshot. A malformed or structurally invalid catalog is preserved and rejected for edits. Reads of display metadata can fall back to the legacy file, and catalog access can retry after restoration. Legacy override files with invalid JSON or a blank title are treated as absent and can be replaced explicitly.
- Serialize disk reads that fill the cache, edits and removals through one store instance per active library. Keep cached display lookup free of I/O. Publish index changes after atomic replacement, and isolate returned snapshot and credit arrays from internal indexes. Resolve files using the canonical library membership, with the original alias ordering. Validate the catalog before deleting an original, and complete related cleanup once original deletion has started. The filesystem operations span multiple files and can be retried if catalog persistence fails.
- Keep existing application method signatures and persisted shapes. Rolling back to 14B1 requires no conversion. Verify byte-compatible fixtures, index isolation, concurrent edits, ownership, failed replacement, corrupt-file recovery, and integrated editor, tree, artist and library-removal behavior.

### 14B3 — analysis results

- Move the `analysis-v13/<id>.json` contract, semantic read validation, obsolete-version cleanup, and lightweight inspection to `TrackAnalysisStore`. Use the queue library's canonical media resolver. Keep the existing content-ID filenames, PCM basename references and JSON property layout. A rollback to 14B2 reads the same files.
- Use the existing independent waveform, rhythm, tonality, metadata, and music-profile DTOs. Move the two value records `TrackAnalysisRun` and `TrackAnalysisTiming` to Analysis.Diagnostics. Keep their public names and constructors and add Playback type forwards. Capture stays in Playback and continues to report its assembly version. Storage uses the canonical PCM frame-size constant to reject frame-count overflow.
- LavPulse reconstructs Playback waveforms and derives a profile when it is missing, invalid or outdated. LavPulse keeps its fast index for preparation decisions, sequences analysis and PCM updates under its existing gate, and turns typed analysis inspection into UI reports. A single physical manifest read supplies its PCM reference and length from the same file version.
- Standalone checks cover existing JSON, rejected foreign paths, optional data, malformed manifests, cancellation and atomic replacement. Consumer checks cover legacy profile reconstruction, a compatible rescan preserving PCM, storage report accounting and the forwarded diagnostics types.

### 14B4 — PCM files and lifecycle

- Introduce `PcmFileStore(QueueLibraryStore)`: own the existing pcm-v1 directory, lexical basename/path validation, overflow-safe canonical PCM byte-length checks, reference-size inspection, strict explicit deletion and best-effort eviction. Startup accepts only the caller's validated retained media/PCM pairs, validates the whole batch before deletion, prunes managed files only, and replaces the unclaimed cache index after successful recovery. Call startup recovery only before playback/preparation starts.
- Move the path-keyed `PcmCleanupQueue` to Storage. Keep per-path pins, deduplication, asynchronous serialized removal, failure completion and shutdown draining. Normalize the entire enqueue batch before publishing pending entries so an invalid path cannot strand a previous entry. The queue performs no disk I/O itself; its callback must enforce ownership, and its caller must exclude active/presented decks and pending preparations.
- LavPulse retains lookahead selection, analysis-derived waveform construction, scheduling under the player cache gate and storage-change notifications. Keep the existing local adapter signatures; the standalone PCM reader/recorder and TrackPreparation remain unchanged. No new dependency on Playback, Caching or MAUI, no PCM/schema/version change; rollback to 14B3 reads the same files.
- Test exact PCM length, overflow, invalid/external names, cancellation before pruning, shared keys and startup replacement, strict versus best-effort deletion, pin/eviction ordering, invalid batch rollback, shutdown drain, and the integrated restore/trim behavior.

## Acceptance

Verify module dependency graph, standalone and integrated checks, cancellation and failure cleanup, format/byte identity, duplicate and resumed import, and source survival during offline transfers. Native Windows/Android acceptance is separate from the fast runner. Do not publish a release or change version/license.
