# Audio module acceptance — stages 17C–17D

Baseline after 17A–17B: `3592fa5a0f162e373609bc4821ed1f5722ddb6a0`.
The source projects are currently .NET 10, not independently published
NuGet packages. Keep their existing LavPulse license and public contracts.

## 1. Choosing a module

Reference the smallest applicable source project. All dependencies travel
through its ProjectReferences; do not copy implementations or manually
add every module. The historical `Laveyana.Audio.Playback` namespace on
some public value types is intentional and **does not** require the
Playback assembly. Use Playback only for actual playback composition.

| Source project / contract | Responsibility | Check project |
| --- | --- | --- |
| [Laveyana.Audio](../../src/Laveyana.Audio/MODULE.md) | Canonical PCM, mixing and Master spectrum | `tests/Laveyana.Audio.Checks` |
| [Laveyana.Audio.Analysis.Loudness](../../src/Laveyana.Audio.Analysis.Loudness/MODULE.md) | Streaming LUFS, sample peak and dynamics | `tests/Laveyana.Audio.Analysis.Loudness.Checks` |
| [Laveyana.Audio.Analysis.Tonality](../../src/Laveyana.Audio.Analysis.Tonality/MODULE.md) | Global/local key and tuning evidence | `tests/Laveyana.Audio.Analysis.Tonality.Checks` |
| [Laveyana.Audio.Analysis.Waveform](../../src/Laveyana.Audio.Analysis.Waveform/MODULE.md) | Streaming waveform and band peaks | `tests/Laveyana.Audio.Analysis.Waveform.Checks` |
| [Laveyana.Audio.Analysis.Rhythm](../../src/Laveyana.Audio.Analysis.Rhythm/MODULE.md) | BeatGrid, BPM, phase and metric evidence | `tests/Laveyana.Audio.Analysis.Rhythm.Checks` |
| [Laveyana.Audio.Decoding](../../src/Laveyana.Audio.Decoding/MODULE.md) | Managed MP3/WAV/Ogg → canonical PCM | `tests/Laveyana.Audio.Decoding.Checks` |
| [Laveyana.Audio.Caching](../../src/Laveyana.Audio.Caching/MODULE.md) | PCM16 recording, file reads and prefetch | `tests/Laveyana.Audio.Caching.Checks` |
| [Laveyana.Audio.Metadata](../../src/Laveyana.Audio.Metadata/MODULE.md) | Display tags and encoded MP3 properties | `tests/Laveyana.Audio.Metadata.Checks` |
| [Laveyana.Audio.Analysis.MusicProfile](../../src/Laveyana.Audio.Analysis.MusicProfile/MODULE.md) | Derived meter, energy, structure and compatibility | `tests/Laveyana.Audio.Analysis.MusicProfile.Checks` |
| [Laveyana.Audio.Analysis.Diagnostics](../../src/Laveyana.Audio.Analysis.Diagnostics/MODULE.md) | LPTR numeric traces and timing DTOs | `tests/Laveyana.Audio.Analysis.Diagnostics.Checks` |
| [Laveyana.Audio.Processing.Equalizer](../../src/Laveyana.Audio.Processing.Equalizer/MODULE.md) | Ten-band EQ and master gain | `tests/Laveyana.Audio.Processing.Equalizer.Checks` |
| [Laveyana.Audio.Processing.Transitions](../../src/Laveyana.Audio.Processing.Transitions/MODULE.md) | Crossfade and transport envelopes | `tests/Laveyana.Audio.Processing.Transitions.Checks` |
| [Laveyana.Audio.Playback.Telemetry](../../src/Laveyana.Audio.Playback.Telemetry/MODULE.md) | Render deadlines, device clock and metrics | `tests/Laveyana.Audio.Playback.Telemetry.Checks` |
| [Laveyana.Audio.Catalog](../../src/Laveyana.Audio.Catalog/MODULE.md) | Track sources and structured catalog | `tests/Laveyana.Audio.Catalog.Checks` |
| [Laveyana.Audio.Storage](../../src/Laveyana.Audio.Storage/MODULE.md) | Media import, manifests and local library persistence | `tests/Laveyana.Audio.Storage.Checks` |
| [Laveyana.Audio.Analysis.Scheduling](../../src/Laveyana.Audio.Analysis.Scheduling/MODULE.md) | Compute leases, track gates and queue analysis | `tests/Laveyana.Audio.Analysis.Scheduling.Checks` |
| [Laveyana.Audio.Analysis.Pipeline](../../src/Laveyana.Audio.Analysis.Pipeline/MODULE.md) | Complete offline analysis of canonical PCM | `tests/Laveyana.Audio.Analysis.Pipeline.Checks` |
| [Laveyana.Audio.Analysis.Encoded](../../src/Laveyana.Audio.Analysis.Encoded/MODULE.md) | Encoded-source analysis, tags and preparation | `tests/Laveyana.Audio.Analysis.Encoded.Checks` |
| [Laveyana.Audio.Playback](../../src/Laveyana.Audio.Playback/MODULE.md) | Playback integration, cache ownership and transport | `tests/Laveyana.Audio.Playback.Checks` |

Start with [modules.json](../../modules.json) for exact dependency and
consumer paths. For a routine change, load the module's `MODULE.md`, the
relevant source files and its check project first; expand to the listed
dependencies or consumers only when a contract, integration or failure
requires it. For BeatGrid work, start with Analysis.Rhythm rather than all
LavPulse sources. PCM feature orchestration is in Analysis.Pipeline;
encoded-file staging/decoder selection is in Analysis.Encoded. UI and native
device integration are in the application host, not these modules.

## 2. Source consumption examples

For example, from a console project next to a LavPulse checkout, reference
one source project (adjust the path to your checkout):

```xml
<ItemGroup>
  <ProjectReference Include="../LavPulse/src/Laveyana.Audio.Analysis.Encoded/Laveyana.Audio.Analysis.Encoded.csproj" />
</ItemGroup>
```

Analyze a managed WAV, MP3 or Ogg/Vorbis selection without playback or
a PCM cache:

```csharp
using Laveyana.Audio.Analysis.Encoded;
using Laveyana.Audio.Playback; // TrackFile and result models; not a Playback assembly reference.

var analyzer = new EncodedTrackAnalyzer(Path.Combine(Path.GetTempPath(), "audio-staging"));
var file = TrackFile.FromPath(path);
var (waveform, audioInfo) = await analyzer.AnalyzeAsync(file, cancellationToken);
var tags = await analyzer.ReadMetadataAsync(file, cancellationToken);
```

The selection's streams are opened and disposed by the operation, and
encoded staging is temporary. Do not retain or use a disposed provider
stream. Native-only formats require the host's internal platform decoder
hook; the standalone public analyzer rejects them before opening the source.
The caller owns scheduling and any extra compute budget for
`parallelKey: true`. Tags can be read separately.

For an already-decoded offline canonical PCM source, reference
Analysis.Pipeline instead of Encoded. The source remains caller-owned:

```csharp
using Laveyana.Audio;
using Laveyana.Audio.Playback;

static TrackWaveform Analyze(IPcmSource source, CancellationToken token) =>
    TrackWaveform.Analyze(source, token);
```

Canonical analysis expects finite-length 48 kHz, interleaved stereo floats
and a zero read at end of input. A real-time cache/source can use zero to
mean temporary starvation instead; do not feed such a source to the
offline pass without adapting its EOF behavior. Do not invoke either
offline analysis path in a real-time render callback.

For metadata only, reference Metadata:

```csharp
using Laveyana.Audio.Metadata;

using var source = File.OpenRead(path);
var tags = AudioMetadataReader.ReadDisplayTags(source, Path.GetFileName(path));
```

Do not dispose an output source or cache reader until its single render
owner has stopped. Caching.Record borrows both input and output stream
and owns neither. The host owns the storage root, compute admission,
destructive library operations and the lifetime of successful PCM output.
Storage snapshots and trace formats remain versioned independently.

## 3. Acceptance sequence

Run the static architecture guard first:

```sh
python3 .github/scripts/check-module-graph.py
```

Run the changed module's check command from the table
(`dotnet run --project <check-project> -c Release`).
Then run the composition suite:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release
```

The suite now audits the full reviewed explicit Playback forwarding set
(48 names) and each expected destination assembly, plus Decoding's PCM16
forward. It checks the public TrackPreparation, TrackWaveform and
EncodedTrackAnalyzer signatures and transient waveform fields. Existing
per-feature checks remain, including compatibility of persisted results.
These are representative migration-critical APIs, not a complete API
snapshot of every public member in all 19 assemblies.

The build workflow compiles the benchmark harness without running long
benchmarks. To evaluate the PCM/encoded extraction, use its explicit
`encoded` scenario, the [comparison instructions](../../tools/benchmark/README.md)
and the manual benchmark workflow. The comparison tool requires identical
fixture signatures for unchanged algorithms and reports measured deltas
without imposing an uncalibrated performance threshold. Do not invent
results if no benchmark has run. The same fixture does not establish
real-track BeatGrid/key accuracy.

| Acceptance evidence | Status at implementation |
| --- | --- |
| 45-project reference graph (19 audio modules, 91 project edges) | Static snapshot verified in 17A–17B; repeat on full checkout |
| Prior 16A CI | Passed on prior revision |
| 16B / 17A–17B CI | Queued at time of review, despite merged PRs |
| Current .NET checks and API manifest | Registered; runtime execution not confirmed |
| Encoded baseline/candidate timing and allocations | Reproducible benchmark supplied; no measurements yet |
| Windows/Android actual playback, resource and native acceptance | Not performed |

Manual platform acceptance should cover managed and native decoders,
device-start/stop, pause/resume, seek, queue and crossfade, prefetch starvation,
cancellation and sustained playback under analysis load on a real device.
Measure render P95/P99/P99.9, missed deadlines/underruns, CPU, peak memory,
temperature and UI frame time as applicable. Record commit, runtime, device
and source fixture; a successful desktop build or synthetic PCM benchmark
does not establish Android performance. iOS/macOS remain separate targets.

## 4. Release boundary

No packages, library versions, public API breaks, cache format migrations
or app releases are needed for this audit. Preserve forwarders and legacy
names until an intentional breaking release. A new module must be registered
in the catalog, solution and fast CI, with its own contract and check path.
Performance and native acceptance remain open until evidence exists.
