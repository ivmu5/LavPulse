# Laveyana.Audio.Caching

Raw PCM16 recording, file-backed PCM playback, bounded read-ahead and a source-frame seek cursor. Depends only on Laveyana.Audio for the canonical format, source contract and PCM16 converter. No codec package, Decoding, Playback, MAUI or track metadata dependency. Existing LavPulse license applies.

## Contract

- Existing cache bytes are unchanged: headerless, signed PCM16 interleaved stereo, 48,000 frames/s, 4 bytes/frame (little-endian on supported targets). The caller supplies the frame count; there is no header or automatic track lookup. No cache invalidation/version bump.
- `PcmCache.Record(IPcmSource, Stream)` returns a pass-through source at 48 kHz. A read produces the source's original float samples and writes their PCM16 representation to the current output position. Recorder never closes the source or stream, does not own file creation/cleanup, rejects other sample rates, incomplete destinations and invalid returned frame counts. A zero-frame read writes nothing. This path is for preparation, not real-time rendering.
- `PcmCache.Open(path, length, start, prefetch)` returns an `IPcmCacheReader`; dispose it after stopping all reads. Length, position, and seeks are measured in source frames (seek clamps to [0,length]). One reader/render owner may read, probe readiness or query remaining frames; another thread can submit seeks through the cursor. Do not call after starting disposal. File opened read-only and allows deletion; prefetch disposal signals the worker and lets it close the file after the outstanding read, never blocks the render owner.
- `ReadAtRate` supports 0.75–1.25 inclusive; `Read` uses rate 1. Destination must contain whole stereo frames. Returns up to 1024 output frames, leaves the rest untouched. `ReadyFor` probes up to 1024 frames (synchronous mode does not promise that disk data is valid). Prefetch uses six 1024-frame pages and a generation-aware worker; starvation returns zero without advancing and sets `Starved`. EOF is zero without starvation; truncated data/worker faults are errors, not false EOF.
- The internal prefetched stream constructor uses the same worker and stream ownership as the file-backed prefetch path. It permits deterministic held-page integration checks without changing the public cache API or the render read path.
- Existing queue/session semantics and private render-owner reposition remain in Playback through the internal bridge. `CachedTrack`, waveform/metadata association, file lifetime policy, crossfade and adaptive buffering decisions remain in Playback. No duplicate PCM processing.

## Development

```sh
dotnet run --project tests/Laveyana.Audio.Caching.Checks -c Release
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
```

Standalone tests cover PCM byte/float parity, public API validation, cursor bounds, EOF/truncation, stream ownership, bounded prefetch generations and page boundaries, worker fault, stale leases, repeated seek and synchronous/asynchronous rate parity. Playback retains crossfade, queue transport, seamless rendering and allocation checks. Actual latency/throughput and native platform acceptance require their normal benchmark and device runs.
