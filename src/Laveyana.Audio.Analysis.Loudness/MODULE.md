# Laveyana.Audio.Analysis.Loudness

Measures loudness from normalized, interleaved 48 kHz stereo float PCM. Independent of MAUI, codecs, DSP and Playback; no runtime project or package dependencies. The existing LavPulse source license applies.

## Contract

- `TrackLoudnessAnalyzer.Add(ReadOnlySpan<float>)`: single-threaded streaming input; whole stereo frames only; nonfinite samples become zero and values are clamped to [-1, 1].
- `Finish()`: returns integrated LUFS, sample peak (not true peak), loudness range and short-term measurements. Can be called repeatedly, does not reset state.
- `TrackLoudness.ShortTermAt(frame)` returns a measured three-second covering window closest by center (earlier on ties), or null for missing coverage. The -120 LUFS floor is not an exact level.
- `TrackLoudness.RecommendedGainDb` and `IsValid`: existing bounded gain and result validation.
- Result types `TrackLoudness` and `LoudnessPoint` deliberately retain the legacy `Laveyana.Audio.Playback` namespace; the Playback assembly forwards those types for existing consumers. Analyzer entry point uses the new namespace. The JSON shape and result version remain unchanged.
- No decoding, resampling, automatic gain application, waveform generation or cache I/O. Callers must supply the documented format.

## Local development

Read `TrackLoudnessAnalyzer.cs`, `TrackLoudness.cs` and `../../tests/Laveyana.Audio.Analysis.Loudness.Checks/LoudnessChecks.cs`. No Playback source is required for local algorithm changes.

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.Loudness.Checks -c Release
```

For changes affecting API/results, additionally run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Playback uses the module from `TrackWaveform` and `ParallelKeyAnalysis`; integration checks are in `MusicProfileChecks`. Native playback and platform deployment require separate verification when affected.
