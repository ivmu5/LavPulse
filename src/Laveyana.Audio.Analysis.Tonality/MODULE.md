# Laveyana.Audio.Analysis.Tonality

Streaming global and local major/minor key estimation from interleaved stereo float PCM. Depends only on Laveyana.Audio for its shared immutable FFT plan (one friend-assembly reference; no code copied). No Playback, MAUI, codec or storage dependency. Existing LavPulse license applies.

## Contract

- `MusicalKeyAnalyzer(sampleRate, compensateTuning: false)`: positive sample rate, initializes one estimator per stream. Use normalized PCM at the supplied rate.
- `Add(ReadOnlySpan<float>, CancellationToken)`: whole stereo frames only; nonfinite inputs become zero. Single-threaded instances; observe cancellation at input and after each committed FFT window, keeping the completed-window state coherent. A cancelled call may commit a prefix; it does not report the consumed length, so production discards the cancelled estimator rather than retrying the interrupted block.
- `Finish()`: returns a global key or null for insufficient evidence. No chord annotation; no reset.
- `FinishLocal()`: returns a snapshot of completed local windows and the current partial group of completed windows; call at the end of the stream for final coverage. Earlier snapshots do not change the grouping of later input. Trailing incomplete windows and coverage beyond the bounded timeline remain unknown; caller handles omitted coverage.
- Result types `TrackMusicalKey`, `MusicalMode`, `TrackKeySection` retain the legacy Playback namespace and are forwarded from the Playback assembly; no cache schema/version changes. `CamelotNumber` is exposed read-only alongside the existing display identity and remains excluded from JSON.
- Mix compatibility is implemented in Analysis.MusicProfile, with the TrackWaveform compatibility facade owned by Analysis.Pipeline and forwarded by Playback. Tonality owns the key estimator and local key results only.

## Local development

Read the module files and `../../tests/Laveyana.Audio.Analysis.Tonality.Checks/MusicalKeyChecks.cs`. For FFT changes, inspect only `../Laveyana.Audio/Dsp/RadixTwoFftPlan.cs` and affected DSP tests.

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.Tonality.Checks -c Release
```

For cross-module contracts run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Primary consumers: TrackWaveform and ParallelKeyAnalysis; integration checks cover prior local-key caches and legacy type resolution. Native acceptance remains separate when affected.
