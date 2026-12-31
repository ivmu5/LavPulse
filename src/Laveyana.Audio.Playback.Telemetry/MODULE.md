# Laveyana.Audio.Playback.Telemetry

Bounded render metrics, deadline pressure, native frame counter unwrapping and device-clock presentation history. Independent of Playback's queue, UI, native output, decoders and storage. Depends only on Audio core for the canonical sample rate. Existing LavPulse source license applies.

## Contract

- `PlaybackRenderMetrics.Record(elapsedTicks, frames, completedAt)`: cumulative fixed histogram (0.25 ms buckets with an overflow bucket), exact maximum and missed deadlines; timestamps/durations use Stopwatch ticks. Invalid durations/frame counts are ignored. Concurrent producers are supported; a snapshot is approximate while writes are in progress. No managed allocations in recording. Default rate 48 kHz; configurable positive sample rate. Attached timeline must use the same rate.
- `PlaybackRenderTimeline(origin, seconds, sampleRate)`: bounded 120-interval history, interval width 1–60 seconds. Nonnegative Stopwatch origin; stale/concurrent records are skipped and counted. Snapshots can omit actively changing intervals, do not block writers, and return chronological valid intervals. Times before origin return an empty result.
- `PlaybackPressureCounter`: simple deadline count independent of the histogram. Enabled is the caller's measurement switch; Record counts any supplied over-budget block. Same sample-rate contract.
- `NativeOutputCounter` is a single-owner mutable value type: unwraps a 32-bit device head, preserving backing counter across resets and ignoring deltas beyond submitted frames. No allocation.
- `AudioPresentationHistory<TSnapshot>`: 512-entry ring of immutable value snapshots; app uses QueueSnapshot without the module depending on it. Append counts actual consumed frames. ReportOutputPosition supplies the device clock, long.MaxValue uses the render clock fallback; optional nonnegative frame delay offsets presentation. SetDelay applies the existing immediate offset; SetDelayGradually slews toward the target using up to one quarter of actual output-clock progression per update. DelayFrames exposes the effective offset. Read picks the latest represented state at or before the presented frame, clamped to oldest/newest retained state. Monitor protects consistent reads/writes; no per-block allocation, but not lock-free. Store immutable snapshots, not mutable backing data.
- Metrics and intervals retain their original bucket/count fields; existing report JSON and sample rate behavior remain unchanged for LavPulse.

## Local development

```sh
dotnet run --project tests/{tests.name} -c Release
```

For queue/display/audio output integration run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Native playback heads and actual Bluetooth/driver latency require device acceptance.

