# Laveyana.Audio.Analysis.Pipeline

Independent offline analysis of canonical 48 kHz interleaved stereo PCM in a
single pass: waveform, tempo/phase and transients, estimated musical key and
local keys, measured loudness, energy, structure and meter hypotheses.
Depends on Audio core, Waveform, Rhythm, Tonality, Loudness, MusicProfile and
Diagnostics timing contracts. No codec, Playback, storage, cache or UI
dependency. Existing LavPulse product license applies.

## Contract

- `TrackWaveform.Analyze(IPcmSource, CancellationToken)` runs the serial
  pipeline; `Analyze(source, token, parallelKey: true)` optionally runs one
  bounded dedicated consumer for key and loudness. The caller must own the
  extra compute budget and must not invoke this synchronous offline pass in
  a real-time render callback. The source remains caller-owned, must
  supply complete stereo frames at 48 kHz, and must return zero at EOF
  (not temporary starvation). Only the valid returned samples are consumed.
  Nonfinite samples normalize to zero and finite out-of-range values clamp.
- Invalid frame counts, empty PCM and unsupported rates fail explicitly.
  Cancellation is cooperative; no partial analysis is returned. The helper
  copies bounded blocks, preserves order, propagates worker errors, drains
  pooled buffers and joins on disposal even if an internal cancellation
  callback throws; callback exceptions cannot mask the original worker fault.
  The serial and parallel evidence
  contracts are identical; wall timing can differ.
- The result `TrackWaveform` retains its existing public name, properties,
  record semantics and JSON shape. Timing and decoder backend are not
  serialized; independent PCM analysis does not infer a decoder backend.
  `TrackRhythmAnalyzer`, `TrackMusicProfileAnalyzer` and
  `MixCompatibilityAnalyzer` accept this result and adapt the lower-level
  modules without copying collections. All four public types retain the
  historical Playback namespace and are type-forwarded by Playback.
- Internal full diagnostic traces remain opt-in for existing report
  consumers. The PCM format is defined by Audio core; the same internal
  normalizer is shared with Decoding. Keep encoded-source staging, decoder
  fallback, cache-file lifetime, detail-page I/O, scheduling and native
  platform admission outside this module.

## Verification

`dotnet run --project tests/Laveyana.Audio.Analysis.Pipeline.Checks -c Release`

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

Standalone checks exercise dependency isolation, both analysis modes,
input boundaries, normalization, caller ownership, parity, bounded
worker backpressure, faults and cancellation. Playback tests exercise
legacy type resolution, actual decoding, cache reuse, full diagnostic reports,
saved data and waveform detail consumers. Native acceptance and actual
performance benchmarks remain separate.
