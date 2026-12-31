# Laveyana.Audio.Analysis.MusicProfile

Derives meter hypotheses, normalized energy and structural sections from existing waveform and rhythm data; compares two track positions for advisory tempo, harmony and energy compatibility. No dependency on Playback, decoding, UI or cache I/O. Uses Audio core, Rhythm, Waveform, Tonality and Loudness result contracts. The existing LavPulse source license applies.

## Contract

- Supply a `MusicProfileInput` in canonical 48 kHz frame coordinates with a non-null point list. The struct borrows the collections; callers must not mutate them while analysis runs. Use an empty list for absent waveform evidence.
- `TrackMusicProfileAnalyzer.Derive(input, existing, token)` reuses a valid current profile, or updates missing/stale derived portions while retaining valid local keys and loudness. It does not read PCM or measure new keys/loudness. `TrackMusicProfile.RecoverValidFeatures` validates revisions independently, retaining valid evidence and clearing unsupported/damaged portions; invalid energy also invalidates dependent structure. This is a read-only projection, not a persisted migration. The existing profile is passed explicitly; the input's MusicProfile field is for compatibility comparisons.
- `MixCompatibilityAnalyzer.Compare(outgoing, outFrame, incoming, inFrame)` reports nullable feature scores and evidence. Unknown or invalid features are not treated as mismatches. Explicitly uncertain local keys are not replaced with the global key. Energy is relative per-track intensity, not absolute loudness. Optional LocalLoudnessDeltaDb is incoming minus outgoing measured local LUFS; it is separate from Score/Evidence and unknown when either window is absent or clipped at the measurement floor. No automatic gain is applied.
- Old result types retain their `Laveyana.Audio.Playback` namespaces and are forwarded by Playback. Existing Playback analyzer entry points are forwarded to Analysis.Pipeline and adapt TrackWaveform without copying collections. Meter derived revision 2 permits five complete ternary bars (15 beats); previous meter revision 1 is readable and selectively refreshed from cached waveform/rhythm evidence. Structure derived revision 2 keeps coarse relative-energy regions but separates their boundaries from semantic labels. Only high relative intensity and zero measured energy without bass/attack evidence receive descriptive labels; other regions use the appended `Unknown` kind, including adjacent distinct regions. Legacy enum values and structure revision 1 remain readable, and stale structure is selectively refreshed from cached energy. Energy derived revision 3 computes its 90th percentile over represented duration, not point count. Revision 2 remains readable and selectively refreshes energy and its dependent structure while retaining meter, tonal and loudness evidence. The persisted profile shape is unchanged; older binaries may reject newer derived revisions or enum values.

## Local development

Read the selected algorithm and the independent checks; inspect the related modules only for their shared result contracts.

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.MusicProfile.Checks -c Release
```

For changes affecting API/results also run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Integration covers the legacy facade, forwarded types, PCM analysis and normalization. Native acceptance is separate.
