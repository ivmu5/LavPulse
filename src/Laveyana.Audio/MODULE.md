# Laveyana.Audio

Dependency-free managed stereo PCM primitives and Master mixing/spectrum.
Existing LavPulse product license applies. The core has no decoding, cache,
storage, playback session, scheduling, platform output or UI dependency.

- `CanonicalPcmFormat` defines 48 kHz, stereo, 1024-frame blocks and
  PCM16 frame size for the audio modules. Do not copy these constants.
- `IPcmSource` reads finite interleaved stereo floats. A short read is
  valid; zero indicates no frames available (offline analysis requires EOF).
  Real-time implementations must avoid blocking or allocating.
- `PcmMixer` accepts distinct sources at a shared positive sample rate,
  applies `PcmInput` gains, zero-pads short reads and clamps the Master.
  One render thread owns the mixer. Source lifetime belongs to the caller.
- `MasterSpectrum` captures the actual Master signal; readers consume the
  published spectrum separately from audio rendering. FFT plans and PCM
  normalization are internal shared implementation details.
- `Pcm16` converts signed PCM16 and normalized float samples, preserving
  saturation and nonfinite-sample handling. Its historical Playback namespace
  and type forwards do not create a Playback project reference.

## Verification

`dotnet run --project tests/Laveyana.Audio.Checks -c Release`

`dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`

Core checks cover format, conversion, mixing and isolation. The consumer
suite covers integration, allocation/throughput and spectrum behavior.
Native device acceptance remains separate.
