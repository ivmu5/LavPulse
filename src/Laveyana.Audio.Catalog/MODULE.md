# Laveyana.Audio.Catalog

Normalized artist/recording catalog, import source contracts, display metadata proposals and profile projections. Depends only on Laveyana.Audio.Metadata; no Playback, MAUI, PCM, analysis, persistence or application reference. Existing LavPulse license applies.

## Contract

- `TrackCatalog.Apply(snapshot, edits)` constructs and validates a new snapshot without mutating the input. Preserve explicit parent choices, group compatible recordings by normalized title and artist identities, and reuse a virtual original's identifier when its file arrives. `Remove` retains a virtual parent when derivatives still refer to it. `Validate` rejects malformed identities, dangling links, cycles and noncanonical media keys.
- Media keys retain the existing uppercase 64-character hexadecimal content ID and canonical audio extension convention. This is intentionally not an arbitrary external catalog identifier. `TrackCatalog.Tree` and `TrackCatalogProfiles.Build` project a previously validated snapshot and a supplied media-key-to-file map; they do not scan storage. Tree construction is iterative. Treat record arrays and snapshots as immutable after publication.
- `TrackCatalogText` retains artist identity normalization, ambiguity-aware credit splitting, version parsing and suggestions. `TrackImportMetadata.Analyze` compares filename candidates with actual tag values and preserves tag provenance (inferred names are not tags).
- `TrackFile`, `TrackFolder`, and `TrackFolderSource` describe lazy imports, not decoders. `FromStream` opens only at copy time, disposes the source and honors cancellation before opening and throughout copying. `OpenCopySource` enables an optimized direct read only if the original copy delegate is still present. The caller that invokes it owns the returned stream. `StorageExtensions` is read-only and `StorageExtension` normalizes .oga to .ogg. Runtime-specific supported extensions remain unchanged; actual decoder support is verified during preparation.
- Service APIs are in `Laveyana.Audio.Catalog`. All 19 previously public DTO/utility types retain their `Laveyana.Audio.Playback` namespace and are forwarded from the Playback assembly, preserving their source names and existing serialized model shape. Previously internal services are now public.
- Laveyana.Audio.Storage owns `catalog-v1.json`, content-addressed files, persisted indexes and user metadata overrides using the existing formats. Platform folder readers and editor integration belong to the application.

## Development

```sh
dotnet run --project tests/Laveyana.Audio.Catalog.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
```

Standalone checks exercise the public API without a Playback reference: filename parsing, tag provenance, artist normalization, virtual originals, explicit hierarchies, profiles, validation, JSON round-trip, deep trees, source ownership, cancellation and extension policy. The integrated runner additionally verifies legacy type resolution and the existing actual local-store catalog and import workflows. Native file picker/drag and platform codec acceptance remain device checks.
