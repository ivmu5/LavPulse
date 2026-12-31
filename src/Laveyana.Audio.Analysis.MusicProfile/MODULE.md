# Laveyana.Audio.Analysis.MusicProfile

Derives meter hypotheses, normalized energy and structural sections from existing waveform and rhythm data; compares two track positions for advisory tempo, harmony and energy compatibility. No dependency on Playback, decoding, UI or cache I/O. Uses Audio core, Rhythm, Waveform, Tonality and Loudness result contracts. The existing LavPulse source license applies.

## Contract

- Supply a `MusicProfileInput` in canonical 48 kHz frame coordinates with a non-null point list. The struct borrows the collections; callers must not mutate them while analysis runs. Use an empty list for absent waveform evidence.
- `TrackMusicProfileAnalyzer.Derive(input, existing, token)` reuses a valid current profile, or updates missing/stale derived portions while retaining valid local keys and loudness. It does not read PCM or measure new keys/loudness. The existing profile is passed explicitly; the input's MusicProfile field is for compatibility comparisons.
- `MixCompatibilityAnalyzer.Compare(outgoing, outFrame, incoming, inFrame)` reports nullable feature scores and evidence. Unknown or invalid features are not treated as mismatches. Explicitly uncertain local keys are not replaced with the global key. Energy is relative per-track intensity, not absolute loudness.
- Old result types retain their `Laveyana.Audio.Playback` namespaces and are forwarded by Playback. Existing Playback analyzer entry points are forwarded to Analysis.Pipeline and adapt TrackWaveform without copying collections. Meter derived revision 2 permits five complete ternary bars (15 beats); previous meter revision 1 is readable and selectively refreshed from cached waveform/rhythm evidence. The serialization shape is unchanged; older binaries may reject the newer derived revision.

## Local development

Read the selected algorithm and the independent checks; inspect the related modules only for their shared result contracts.

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.MusicProfile.Checks -c Release
```

For changes affecting API/results also run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Integration covers the legacy facade, forwarded types, PCM analysis and normalization. Native acceptance is separate.
