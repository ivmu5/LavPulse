# Laveyana.Audio.Analysis.Encoded

Reusable offline encoded audio analysis and preparation. Depends on Audio
core, Analysis.Pipeline, Rhythm (internal diagnostic trace), Decoding,
Metadata, Catalog and the raw PCM helper in Caching. No Playback, storage,
scheduling or UI dependency; the existing LavPulse product license applies.

## Contract

- `new EncodedTrackAnalyzer(stagingDirectory).AnalyzeAsync(TrackFile.FromPath(path), token)`
  produces the existing `TrackWaveform` and native `TrackAudioInfo` without
  creating a PCM file or a playback session. Managed MP3, WAV and Ogg/Vorbis
  are portable; the existing internal host decoder hook supports native
  formats and retries managed MP3/Ogg after `InvalidDataException`. Native-only
  selections are rejected before opening or staging when no platform hook is supplied.
- Seekable supported streams are analyzed in place. Non-seekable streams,
  native-format streams requiring a file, and custom `CopyToAsync` selections
  use an exclusively created encoded staging file deleted on close, including
  failure/cancellation. The directory is created lazily for analysis. Opened
  streams belong to the operation, not the result; a custom provider copy
  must observe its cancellation token. No implicit reads of `LocalPath`
  bypass a replaced copy delegate.
- `ReadMetadataAsync` reads display tags without decoding PCM. The internal
  optional compute lease covers only synchronous tag parsing, not provider
  opening or copying. Preserve the previous tag behavior for nonseekable
  streams. MP3 audio properties use the existing metadata reader.
- Analysis is offline. The caller owns scheduling and any extra compute
  budget for `parallelKey: true`. Cancellation is cooperative; no partial
  result is published. Detailed rhythm tracing remains internal and opt-in.
- The internal preparation path optionally records canonical PCM16 using
  the existing Caching helper, retaining an existing waveform only when
  frame counts agree; mismatch triggers reanalysis of recorded PCM. A partial
  output belongs to the preparation operation until successful return and is
  removed on failure or cancellation. A pre-existing output is never deleted
  or overwritten. Failed native decoding discards only its own output before
  retry. Successful output ownership transfers to the Playback adapter.
- Playback retains `TrackPreparation`, `CachedTrack`, its existing public API,
  legacy platform decoder injection, diagnostics snapshots and cache file
  naming/lifecycle. Persisted waveform/PCM contracts and algorithms are unchanged.

## Verification

`dotnet run --project tests/Laveyana.Audio.Analysis.Encoded.Checks -c Release`

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

Standalone checks exercise dependency isolation, seekable and non-seekable
input, custom provider copies, tag and waveform parity, cancellation,
malformed input, optional PCM ownership and frame-count reuse. Existing
Playback tests cover native-hook failure/retry, cancellation, metadata
compute admission, PCM import and application integration.

See the [module acceptance guide](../../docs/architecture/audio-module-acceptance.md) for source-reference examples and the manual encoded-analysis benchmark; no runtime measurements or native acceptance are implied by this contract.
