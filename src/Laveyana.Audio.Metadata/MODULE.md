# Laveyana.Audio.Metadata

Reads encoded display metadata and MP3 bitstream properties independently of playback, PCM decoding, storage and UI. No internal project dependency; uses the existing NVorbis 0.10.5 package only for Ogg Vorbis tags. Existing LavPulse license applies.

## Contract

- `AudioMetadataReader.ReadDisplayTags(source, fileName)`: select by file extension, case insensitive. MP3 reads ID3v2.3/v2.4 from the current stream position (supports forward-only streams), title/artist/album and selected PNG/JPEG APIC. Tags are bounded to 8 MiB, artwork to 3 MiB. Existing front-cover preference, text encodings, unsupported flags and truncation rules are unchanged. Seekable Ogg/OGA rewinds and reads title/artist/album via NVorbis; artwork is not extracted from Ogg. Unsupported extensions, non-seekable Ogg and handled malformed tags fall back to the file name without extension.
- `TrackMetadata.TitleFromFileName` exposes the previously internal provenance as a public getter, with internal initializer and JSON ignore to preserve the existing serialized shape. Stream ownership always remains with caller; position can change.
- `ReadMp3AudioInfo(source, token)`: a readable, seekable stream is probed from its start; compatible frames establish sync, skip ID3 and seek headers, determine mean encoded bitrate, original sample rate, VBR and channel mode. Returns null when compatible frames cannot be confirmed. Existing bounded header windows, free-format handling and cancellation are retained. The source position is not restored.
- Public legacy `TrackMetadata`, `TrackAudioInfo`, `TrackChannelMode` keep their names and are forwarded from Playback; no cache or report schema changes. Non-MP3 technical properties currently derived during decoding remain in Playback's track preparation; catalog, import naming policy, metadata overrides and storage remain consumers.

## Development

```sh
dotnet run --project tests/Laveyana.Audio.Metadata.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
```

Standalone tests preserve existing MP3 VBR/free-format/header-window and ID3 artwork selection/encoding checks, and exercise the public API with actual synthetic tagged Vorbis, forward-only ID3, fallback, truncated/oversized tags, cancellation, stream ownership and JSON shape. The full Playback runner covers type forwarding, metadata import/provider admission, track preparation and catalog behavior. Native builds and real-file corpus/benchmark acceptance remain separate.
