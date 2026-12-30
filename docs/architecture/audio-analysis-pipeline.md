# Stage 16 — reusable track analysis and preparation

## 16A — canonical PCM analysis

The existing TrackWaveform.Analyze pass already orchestrates the independent
Waveform, Rhythm, Tonality, Loudness and MusicProfile modules in one read of
canonical PCM. It is still owned by Playback, and its normalizer is in
Decoding even for callers supplying already decoded PCM. Moving the algorithms
again or copying result models would add unnecessary overhead and API churn.

- Introduce Laveyana.Audio.Analysis.Pipeline (net10.0, existing LavPulse license).
  Depend on Audio core and the six analysis modules for waveform, rhythm,
  tonality, loudness, music profile and diagnostic timings; no Playback,
  codecs, storage, cache, scheduling or UI dependency.
- Move the existing TrackWaveform public record, parallel key/loudness worker,
  and waveform-based rhythm/profile/compatibility facades to Pipeline.
  Retain their full names, public members, JSON shape and equality semantics;
  add Playback type forwards for all relocated public types. Use the existing
  canonical PCM format, not a second definition of rate/channels.
- Add a public Analyze(source, token, parallelKey) overload for independent
  callers that explicitly own a helper lane. Keep serial default and internal
  trace entry point. Do not select threads or change analysis parameters,
  algorithms, ordering, diagnostics, confidence, persisted formats or cache
  versions. Input remains borrowed, synchronous, finite-length stereo PCM
  at 48 kHz; zero read ends the offline pass. Caller owns the source.
- Place the existing internal vectorized PCM normalizer in Audio core, shared
  by Decoding and Pipeline, with friend assembly access rather than a new
  public DSP surface or codec dependency. Keep the existing normalization code.
  Grant Pipeline friend access to Rhythm's existing low-level orchestration
  primitives; do not make those implementation types public.
- CachedTrack-backed display detail page reading stays in Playback as a
  separate internal reader (it requires prepared PCM file ownership).
  Keep existing file and rendering behavior; update consumers accordingly.
  Preserve version reporting from Playback where callers previously used
  TrackWaveform's assembly for build provenance.
- Move pure parallel PCM checks into a standalone Pipeline check project,
  extend with independent dependency/public overload checks and malformed,
  empty, cancelled PCM inputs. Keep Playback integration for type resolution,
  actual decode/cache, detail pages, report and full rhythm/profile parity.
  Add module catalog, solution and fast CI check. No version changes,
  package publication, or releases.

## 16B — encoded-file analysis and preparation

After accepting the PCM boundary, audit TrackPreparation's source staging,
decoder fallback, metadata, optional PCM recording and diagnostic snapshots.
Keep file/cache ownership and cancellation explicit; allow independent callers
to analyze an encoded source without creating a playback session or PCM cache.
Adapt Playback's existing TrackPreparation/CachedTrack facade without changing
public or persistent contracts unless required and separately planned.

### 16B extraction contract

- Introduce `Laveyana.Audio.Analysis.Encoded` for encoded-source staging, metadata,
  decoder selection/fallback and reuse of the canonical PCM pipeline. Managed
  callers can analyze a `TrackFile` without Playback or a PCM cache.
- Keep optional PCM file creation as an internal preparation operation;
  use the existing raw Caching helpers rather than duplicate recording or
  reading. Track exclusive output ownership on creation and discard only
  that output on failure. Transfer ownership only after source disposal and
  cancellation checks. Preserve frame-count mismatch reanalysis.
- Preserve the Playback `TrackPreparation` façade and all existing public
  entry points, native decoder factory, report snapshot and cache format.
  No version or package changes. Register independent checks and run existing
  Playback integration checks; platform acceptance is a separate requirement.

See [the encoded analysis module contract](../../src/Laveyana.Audio.Analysis.Encoded/MODULE.md).
