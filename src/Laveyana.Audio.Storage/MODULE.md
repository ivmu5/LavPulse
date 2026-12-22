# Laveyana.Audio.Storage

Path-based storage primitives for local audio libraries. Depends only on Catalog and its Metadata dependency; no Playback, MAUI or device SDK. Existing LavPulse product license applies.

- `ContentAddressedMediaStore.CopyAsync(TrackFile, CancellationToken, acquireCompute?)` owns the temporary file, hashes imported content in 128 KiB blocks, preserves the canonical extension and returns a path-backed TrackFile. The optional lease covers only hashing, not provider I/O. Callers own the directory and coordinate destructive operations. Existing same-length duplicates are retained; truncated ones are replaced.
- `AtomicJsonFile.ReadAsync/WriteAsync` require a caller-supplied source-generated JsonTypeInfo. Missing/malformed JSON returns null; other I/O errors propagate. Writers flush to disk and replace by rename; caller must coordinate concurrent updates. Cancellation before commit leaves the prior file intact. This is not a multi-file transaction.
- `LibraryStorageTransfer` is an offline copy for a closed library. It checks paths and regular trees, copies and verifies SHA-256, preserves the existing transfer marker and queue-last order, and retains the source. Caller commits the active root before Confirm and any source cleanup. Product-specific root selection stays in LavPulse.
- `QueueLibraryStore` owns the existing queue.json and library memberships. It restores only canonical existing originals, preserving legacy queue-only manifests, ordering, aliases and the exact current-track instance. `QueueRestoreResult.CanPruneQueueCache` is false when a manifest is missing, malformed, incomplete or its selected track cannot be resolved. The host decides whether/how to evict derived data. Restore is additive to existing memberships, intended for startup.
- `StoredQueue`, `StoredTrack`, `StoredFolder` and `StoredLibraryTrack` retain the legacy JSON shape. Membership snapshots isolate folder arrays; deferred writes capture track-array and membership state before execution. Callers must order writes and keep supplied SaveAsync snapshots unchanged until completion.
- `ContentAddressedMediaStore.GetOwnedMediaKey` checks canonical path ownership without requiring the original to exist. It is a lexical path check, not a filesystem sandbox or symlink policy.
- Stage 14B1 leaves catalog/display-metadata persistence, analysis and PCM lifecycle in the application, with the original file layout and no persisted-format migration. Stage 14B2 is documented in docs/architecture/audio-storage-extraction.md.

## Verification

`dotnet run --project tests/Laveyana.Audio.Storage.Checks -c Release`

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

The standalone runner uses the actual filesystem and public storage API. The integrated runner exercises real queue, catalog, analysis cache and transfer consumers. Device/OS acceptance remains separate.
