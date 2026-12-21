# Laveyana.Audio.Processing.Equalizer

Ten-band stereo peaking-filter cascade and master gain. Depends only on Audio core's `IPcmSource` contract and channel count. No Playback, MAUI, device, spectrum or storage dependencies. The existing LavPulse source license applies.

## Contract

- `EqualizerSettings` is an immutable snapshot. The ten band centers and ±12 dB limits are unchanged; non-finite gains become zero. The public settings type deliberately keeps its legacy `Laveyana.Audio.Playback` namespace, forwarded from the Playback assembly.
- `MasterEqualizerSource(IPcmSource)` wraps a source of interleaved stereo frames with a fixed positive sample rate. Bands at or above Nyquist are skipped. The processor does not own or dispose the source. It changes gain, not playback rate.
- `Configure(settings)` prepares and publishes coefficients away from the render thread; `Read(destination)` blends old/new filter banks over 10 ms without managed allocations. A newer configuration during a blend takes effect after the existing blend, at a subsequent read. Never call Configure on the render thread.
- `Reset()` clears history and adopts the latest configuration for a new output run; use it only when the render thread is stopped. One consumer owns Read/Reset.
- Short reads process only returned frames; invalid frame counts throw. Flat/disabled steady-state bypass is bit-exact for conforming PCM. The source contract requires finite normalized samples; enabled gain may exceed unity, and this module is not a limiter.

## Local development

```sh
dotnet run --project tests/{tests.name} -c Release
```

The independent checks cover settings, each center-frequency response, low sample-rate behavior, stereo isolation, reset, ramp changes, frame bounds and render allocations. For consumer changes run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release` (includes output/FFT and settings integration). Native audio acceptance remains separate.
