# Laveyana.Audio.Analysis.Rhythm

BPM, confirmed and predicted beat positions, onset detection, local tempo/phase, metric families, spectral hypotheses, and diagnostic decoders. Depends only on Laveyana.Audio (canonical 48 kHz rate and shared FFT, with friend assembly access). No dependency on Playback, decoding, storage, Waveform, MAUI or other analysis assemblies. Existing LavPulse license applies.

## Contract

- `RhythmAnalyzer.AnalyzeEnergy(IReadOnlyList<RhythmEnergy>, framesPerHop, totalFrames, CancellationToken)`: accepts averaged low/mid/high band energy in canonical 48 kHz PCM coordinates (100 Hz / 480 frames per hop recommended). Positional length must match ceil(totalFrames / framesPerHop). Does not decode PCM or calculate spectral hypotheses by itself; that orchestration lives in Analysis.Pipeline.
- `RhythmAnalyzer.IsValid`: validates result coordinates, limits, confidence and section/prediction consistency. Confirmed beats and unverified predictions are distinct. Section phase alignment preserves unverified predictions and abstains from a replacement that would collide with them. This applies to fresh rhythm analysis; it does not automatically reanalyze existing cached grids. Do not treat predicted beats or metric hypotheses as confirmed mixing beats.
- Legacy result types retain their `Laveyana.Audio.Playback` namespace; six public types are forwarded by Playback. `RhythmEnergy` is now public for independent callers. Legacy `TrackRhythmAnalyzer` remains a facade (including saved waveform conversion), now owned by Analysis.Pipeline and forwarded by Playback. Report schema/version and cache representation are unchanged.
- `GlobalUsings.cs` maps the former sample rate name to the canonical core PCM format while preserving source compatibility. It does not create a Playback assembly dependency.
- Diagnostics remain opt-in. The PCM pipeline can populate the internal trace; TrackDiagnosticSnapshot (ties together waveform, media info and trace) stays in Playback for the encoded-file boundary.

## Local development

Use the smallest relevant area:
- Beat tracking/phase: TrackRhythmAnalyzer*.cs, RhythmBandEvidence, RhythmPhasePrefix, RhythmTempoContinuity, RhythmBassOctave, RhythmTempoPath, RhythmLagDotProducts.
- Tempo candidates/metrics: RhythmHypothesis*, RhythmHarmonicFamily, RhythmMetricHierarchy, RhythmMetricSelector.
- Spectral evidence: RhythmSpectralFlux, RhythmAuditFlux, RhythmAuditAutocorrelation.
- Audit paths/templates: RhythmJointDecoder*.cs, RhythmTemplateAnalyzer*.cs, RhythmEventClassifier, RhythmPhaseAgreement.
- Public results: TrackBeatGrid.cs; diagnostics: TrackRhythmTrace.cs.

Autonomous tests (no Playback, MAUI or codecs):
```sh
dotnet run --project tests/Laveyana.Audio.Analysis.Rhythm.Checks -c Release
```
The standalone project links the existing four pure rhythm test files in the Playback check directory (not duplicates), plus the extracted high-resolution energy tests. This preserves the existing shared test paths.

For shared consumer contracts also run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Existing PCM, report, cache, variable tempo and parallel analysis tests are retained. Native performance and real-track acceptance require separate validation. The separate BeatGrid refinement PR #335 has been merged; this note does not establish real-track accuracy or platform acceptance.
