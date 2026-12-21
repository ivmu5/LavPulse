# Laveyana.Audio.Processing.Transitions

Stereo crossfade and transport envelopes. Depends only on Audio core's `IPcmSource` contract and channel count, not Playback, queue, MAUI, devices or storage. Existing LavPulse source license applies.

## Contract

- `HyperbolicFade.Gains(progress)`: finite normalized progress in [0,1]; mirrored, equal-power gains. `Mix(outgoing, incoming, fadePosition, fadeLength)` overwrites outgoing with mixed stereo PCM. Buffers must have equal lengths, whole frames and no overlap; the frame range must lie within a fade of at least two frames. Zero-length buffers are valid at the end. Use the existing immediate switch policy for zero/one-frame crossfades.
- The SIMD path retains the original curve and scalar arithmetic; extremely long fades outside float32's exact integer range use the scalar path.
- `TransportFadeSource(source, startMilliseconds)` wraps a source with fixed positive sample rate. Duration is 0–3000 ms, calculated from that rate. It owns neither the source nor the queue. One render consumer calls Read; a controller can request one outgoing fade through RequestPause. Zero duration stops before reading another block; pausing before audible startup does not consume frames.
- Partial startup reads advance only by consumed frames. An empty pause read permits retry; a nonempty short pause tail tapers to zero and finishes the outgoing envelope, preventing later gain resurrection. LastReadFrames reports actual consumed frames. No writes outside consumed frames. Invalid frame counts/durations throw.
- Fades do not normalize or limit the summed signal and do not allocate in the render loop.

## Local development

```sh
dotnet run --project tests/{tests.name} -c Release
```

For queue/native-output integration run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. The benchmark harness resolves both old and new fade types for revision comparisons; managed harness build is checked in CI, performance measurements and native hardware acceptance are separate.
