# Laveyana.Audio.Playback

Playback is the composition layer for prepared PCM, transport, queue mixing,
render control and platform output contracts. It depends on the reusable Audio
modules listed in modules.json, not on native UI, Storage or Scheduling.
Existing LavPulse product license applies.

- `TrackPreparation` adapts Analysis.Encoded, exposes the legacy import and
  metadata API, and takes ownership of `CachedTrack` PCM only after
  preparation succeeds. Independent callers should use Analysis.Encoded
  or Analysis.Pipeline instead of constructing a playback session.
- `PlaybackSession` owns its run and readers, but callers retain prepared
  track files until playback completes. The host chooses native audio output.
- Queue and mixed playback coordinate independent source cursors, transitions,
  equalization, spectrum snapshots and render telemetry. Keep blocking
  preparation and storage I/O outside the render callback. QueuePlaybackSession
  supports an immediate visual delay or SetVisualDelayGradually for live
  deck/spectrum compensation; audio transport is unchanged.
- Existing legacy public namespaces, type forwards and persisted shapes are
  intentional compatibility surfaces, not duplicate implementations; retain
  them until an explicitly planned breaking version.

## Verification

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

The consumer checks exercise module interoperability, imports, queue
behavior, compatibility, diagnostics and resource usage. Native platform
builds and real device acceptance require their own checks.

The aggregate compatibility check verifies the entire explicit forwarding set and owners, and pins the migration-critical public signatures. See [module acceptance](../../docs/architecture/audio-module-acceptance.md).

