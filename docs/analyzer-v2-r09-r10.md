# R09/R10 — energy normalization and analysis-depth measurement

Base: `edab0999b13b2c3e2b07831dd6c159b3dba11e49` (#362; fast CI success run 52939823108). No app/package release or physical cache schema change.

## R09: represented-time normalization

Previous energy normalization used sorted bin index floor((n-1)*0.9), weighting a short final interval as a full bin. For a four-second region of amplitude .5 followed by one frame at .02, with no transient contribution, the old .025 reference floor produces a tail intensity .64; the duration-weighted reference .4 yields .04. Define P90 as the first intensity whose accumulated duration reaches ceil(0.9 * represented frames). Keep the existing raw power and attack-density model, minimum reference .025 and normalized [0,1] range. Sorted scratch stays bounded by the energy timeline; it is not in the playback hot path.

Historical 14-track Windows export: replay raw power from exported waveform and attack density, using represented bin widths, 221 bins / 852.376 seconds. Prior normalization reproduced the saved relative energies within 1.33e-7 absolute error. All 14 tracks had partial tails; 13 references changed. Time at exactly saturated relative energy 1 changes from 176 s to 124 s (29.5% less saturated time); largest absolute energy change .035215, duration-weighted mean absolute change .006519. These are descriptive offline differences, not proof of semantic/subjective accuracy.

Energy derived revision 3 reads previous revision 2 and refreshes energy plus its dependent structure from cached waveform/rhythm; meter, local key and PCM-derived loudness remain reusable. Older binaries may reject new derived revisions. No PCM decode or destructive migration. Check quiet/loud one-frame tails, equal-width exact 90% boundary, selective rederivation and existing structure behavior.

## R09: local measured loudness

Add binary-search ShortTermAt for the covering three-second window with nearest center (earlier on ties). Missing gaps/tails and malformed measurements do not extrapolate. -120 LUFS is a stored floor, not an exact level. The optional advisory LocalLoudnessDeltaDb in MixCompatibility uses both current measured windows above that floor, incoming minus outgoing. It does not change Score, Evidence, queue, automix or normalization gain, and does not substitute integrated LUFS. The additive property is omitted from JSON when null; persisted TrackLoudness shape/version and PCM DSP are unchanged.

Historical report 818 short-term windows across all 14 tracks, covering 846/852.376 s (99.25%); unmeasured tails 6.376 s. No floor-limited windows in this cohort. Preserve unknown evidence. Tests cover overlap/ties, exclusive boundaries, gaps/tail, extreme coordinates, malformed/unknown and signed local loudness difference independent of the existing score. No vocal, percussion or harmonic-saturation classifier inferred from unsupported envelope data.

## R10: analysis modes and gates

Normal and diagnostic analysis already share normalized PCM, waveform/rhythm envelope and normal spectral hypotheses. Diagnostics additionally build the 100 Hz audit spectral flux, audit paths and crossfit templates. They are not a confidence-controlled fast/full algorithm pair. Removing legacy spectral hypotheses or promoting an early accept rule without independent reference results risks quality regressions.

Historical 14 Windows diagnostic timings: audit-only stages total 21.428 s / 52.347 s wall time (40.93% aggregate; per-track 38.78–41.97%). Audit spectral 18.303 s, paths 3.019 s, templates .106 s. Inline key mode for all tracks. These sums are diagnostic-run measurements, not observed standard-mode speedups or false-accept rates.

Extend the existing synthetic analysis benchmark from confirmed-beat-only hash to full persisted waveform signature and require ordinary/diagnostic parity. New optional analysis-pair mode runs a user-provided local encoded file through the same TrackPreparation decoder, standard/diagnostic modes with one warmup/five timed iterations each; checks waveform and metadata parity plus audit timing evidence. No audio or diagnostic files are published. Sequential measurement is subject to thermal/order effects. Integration checks exercise a small variable pulse signal with a partial tail and silence, comparing complete persisted JSON while requiring audit traces.

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.Loudness.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Analysis.MusicProfile.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
dotnet run --project tools/benchmark/LavPulse.Benchmarks.csproj -c Release -- analysis-pair /path/to/track.wav
```

Historical numerical replay completed; local .NET SDK is absent. New C# checks, benchmark build and runtime pairing await CI/device execution. Independent labeled audio, repeatable quality/time/resource comparison and false-accept gate remain open. No speculative adaptive-depth or confidence threshold change. Continue R11/R12.
