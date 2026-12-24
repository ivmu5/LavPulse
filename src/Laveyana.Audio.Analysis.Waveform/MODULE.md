# Laveyana.Audio.Analysis.Waveform

Streaming stereo waveforms and PCM16 interval measurements, with bounded peak reduction. No runtime assembly, codec, file I/O, Playback or UI dependency. Existing LavPulse license applies.

## Contract

- `StreamingWaveformAnalyzer(sampleRate)`: positive input sample rate, one stream per instance. `Add(ReadOnlySpan<float>, CancellationToken)` accepts whole interleaved stereo frames, normalizes invalid samples to zero and clamps finite samples. Cancellation is observed at block/interval boundaries; discard cancelled instances if a complete result is required.
- `Finish()`: immutable-by-API envelope with frame coordinates and peak / low / mid / high points. Starts at 25 points/sec (integer interval), merges adjacent pairs whenever the complete point count reaches 8192; includes a final partial point. No invented point for empty input. No adding after finish.
- `WaveformBandFilter`: construct with a sample rate; mutable value type. Do not copy or default-initialize mid-stream. `Process` requires normalized finite PCM and returns the component-wise maximum of both channels. `MeasurePcm16` uses the same filter and preserves its state between intervals.
- `WaveformEnvelopeBuilder`: advanced one-pass API. Feed finite, nonnegative component-wise peaks for up to FramesRemaining frames. It shares the same accumulator as the standalone analyzer. It lets the PCM analysis Pipeline reuse one set of band measurements for waveform and rhythm energy.
- `WaveformPoint` retains the old Playback namespace and is forwarded from the Playback assembly; no cache schema/version changes. `TrackWaveform` now lives in Analysis.Pipeline; CachedTrack-backed detail page I/O stays in Playback as `WaveformDetailReader`. Neither is an algorithm dependency.

## Local development

Read the module files and `../../tests/Laveyana.Audio.Analysis.Waveform.Checks/WaveformChecks.cs`.

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.Waveform.Checks -c Release
```

For shared processing or contracts also run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Consumers: TrackWaveform and WaveformDetailReader; integration tests verify envelope parity, old type lookup, PCM detail and existing rhythm/parallel behavior. Native rendering and performance benchmarks are separate acceptance checks.
