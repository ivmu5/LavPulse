# Laveyana.Audio.Decoding

Managed MP3 (NLayer 3.0.1), RIFF/WAV PCM and IEEE float, and Ogg Vorbis (NVorbis 0.10.5); canonical 48 kHz stereo conversion and PCM16. Depends only on Laveyana.Audio and the existing codec packages. Existing LavPulse license applies.

## Contract

- `AudioDecoder.OpenMp3/OpenWave/OpenVorbis(Stream)` selects an explicit managed format and returns a disposable `IDecodedAudioSource`. Provide a readable, seekable encoded stream at its start and keep it available for the decoder lifetime. Dispose the decoder before disposing the source. It is not a real-time output callback.
- `Read(Span<float>)` returns complete interleaved stereo frames, not sample count; only writes returned samples. Empty or one-float destination does not advance source. Native metadata is exposed separately from output rate; resampling, anti-aliasing, clipping, end-of-stream and disposal semantics are preserved.
- `Pcm16.Encode/Decode` preserve the existing conversion and bounds rules. Pcm16 lives in the shared Audio core, retains its old namespace and is forwarded by both Decoding and Playback.
- The internal PCM normalizer is shared with Analysis.Pipeline in Audio core. ID3 and Vorbis tag parsing belong to Laveyana.Audio.Metadata; platform decoder selection/fallback and encoded-file preparation belong to Analysis.Encoded. Playback supplies the optional native decoder factory and owns cache files after preparation. The PCM analysis pass lives in Analysis.Pipeline. Raw PCM recording and read-ahead belong to Laveyana.Audio.Caching; Playback still manages cache-file lifetimes.

## Development

```sh
dotnet run --project tests/Laveyana.Audio.Decoding.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
```

Standalone checks exercise irregular decoder blocks, native-rate conversion, resampling, invalid samples, disposal, RIFF padding, public WAV entry point and exhaustive PCM16 conversion. Playback retains the actual MP3/OGG/WAV integration checks and cache/fallback checks. No change to package versions, storage schemas or algorithms. Platform backends require their normal device acceptance builds.
