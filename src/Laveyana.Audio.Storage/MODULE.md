# Laveyana.Audio.Storage

Path-based storage primitives for local audio libraries. Depends only on Catalog and its Metadata dependency; no Playback, MAUI or device SDK. Existing LavPulse product license applies.

- `ContentAddressedMediaStore.CopyAsync(TrackFile, CancellationToken, acquireCompute?)` owns the temporary file, hashes imported content in 128 KiB blocks, preserves the canonical extension and returns a path-backed TrackFile. The optional lease covers only hashing, not provider I/O. Callers own the directory and coordinate destructive operations. Existing same-length duplicates are retained; truncated ones are replaced.
- `AtomicJsonFile.ReadAsync/WriteAsync` require a caller-supplied source-generated JsonTypeInfo. Missing/malformed JSON returns null; other I/O errors propagate. Writers flush to disk and replace by rename; caller must coordinate concurrent updates. Cancellation before commit leaves the prior file intact. This is not a multi-file transaction.
- `LibraryStorageTransfer` is an offline copy for a closed library. It checks paths and regular trees, copies and verifies SHA-256, preserves the existing transfer marker and queue-last order, and retains the source. Caller commits the active root before Confirm and any source cleanup. Product-specific root selection stays in LavPulse.
- The application retains the queue/catalog/analysis/PCM state and the existing file layout. Stage 14A introduces no persisted-format migration. Stage 14B is documented in docs/architecture/audio-storage-extraction.md.

## Verification

`dotnet run --project tests/Laveyana.Audio.Storage.Checks -c Release`

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

The standalone runner uses the actual filesystem and public storage API. The integrated runner exercises real queue, catalog, analysis cache and transfer consumers. Device/OS acceptance remains separate.
