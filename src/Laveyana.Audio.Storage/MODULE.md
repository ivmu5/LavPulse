# Laveyana.Audio.Storage

Path-based storage primitives for local audio libraries. Depends only on Catalog and its Metadata dependency; no Playback, MAUI or device SDK. Existing LavPulse product license applies.

- `ContentAddressedMediaStore.CopyAsync(TrackFile, CancellationToken, acquireCompute?)` owns the temporary file, hashes imported content in 128 KiB blocks, preserves the canonical extension and returns a path-backed TrackFile. The optional lease covers only hashing, not provider I/O. Callers own the directory and coordinate destructive operations. Existing same-length duplicates are retained; truncated ones are replaced.
- `AtomicJsonFile.ReadAsync/WriteAsync` require a caller-supplied source-generated JsonTypeInfo. Missing/malformed JSON returns null; other I/O errors propagate. Writers flush to disk and replace by rename; caller must coordinate concurrent updates. Cancellation before commit leaves the prior file intact. This is not a multi-file transaction.
- `LibraryStorageTransfer` is an offline copy for a closed library. It checks paths and regular trees, copies and verifies SHA-256, preserves the existing transfer marker and queue-last order, and retains the source. Caller commits the active root before Confirm and any source cleanup. Product-specific root selection stays in LavPulse.
- `QueueLibraryStore` owns the existing queue.json and library memberships. It restores only canonical existing originals, preserving legacy queue-only manifests, ordering, aliases and the exact current-track instance. `QueueRestoreResult.CanPruneQueueCache` is false when a manifest is missing, malformed, incomplete or its selected track cannot be resolved. The host decides whether/how to evict derived data. Restore is additive to existing memberships, intended for startup.
- `StoredQueue`, `StoredTrack`, `StoredFolder` and `StoredLibraryTrack` retain the legacy JSON shape. Membership snapshots isolate folder arrays; deferred writes capture track-array and membership state before execution. Callers must order writes and keep supplied SaveAsync snapshots unchanged until completion.
- `ContentAddressedMediaStore.GetOwnedMediaKey` checks canonical path ownership without requiring the original to exist. It is a lexical path check, not a filesystem sandbox or symlink policy.
- `TrackCatalogStore` shares a root and canonical media resolver with `QueueLibraryStore`. Use one catalog store per active library. It reads and writes the existing `catalog-v1.json` and `metadata-v1/<media-key>.json`. Writes and cold reads share a gate. The cached display lookup uses the stored media path and performs no I/O. Snapshots and credit arrays returned to callers are isolated from the index.
- Catalog edits require existing canonical originals. Edits build a validated snapshot and publish it after atomic replacement. Missing catalogs start empty. A damaged catalog is preserved for recovery and blocks edits and original deletion. Display reads can fall back to valid legacy overrides and retry after the catalog has been restored. Structured catalog values take precedence. Malformed or blank-title overrides can be replaced by an explicit save.
- `DeleteTrackAsync` removes the original and its memberships, clears its legacy override on a best-effort basis, and updates the catalog. If the catalog write fails after original deletion, retry using the same track identity. The caller coordinates playback/analysis, serializes active access to the original, and schedules the queue save. The host adapts catalog queries to editor UI, reconstructs analysis, and manages the PCM lifecycle.

## Verification

`dotnet run --project tests/Laveyana.Audio.Storage.Checks -c Release`

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

The standalone runner uses the actual filesystem and public storage API, including existing JSON fixtures, concurrent edits, mutation isolation, and failed or damaged catalog recovery. The integrated runner exercises real queue, catalog, analysis cache and transfer consumers. Device/OS acceptance remains separate.
