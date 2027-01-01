# R15 — Intelligent automix diagnostic evidence (partial)

Baseline: `eddbeacd6e79191306799507b4e6f4c79a22aedc` (merged #362). The existing
opt-in automix distinguishes two lifetime start counters but not why a pair
fell back, which plan was actually used, or which observed frame coordinates
and local beat/tempo bounds justified it. There is no new classifier, analysis
model, acceptance-threshold change, cache schema, or package version here.

## Decision evidence and resource bounds

- The control-path planner returns a separate rejection code without changing
  candidate ordering or acceptance. With multiple considered candidates the code
  describes the deepest failed gate of any candidate, not an exhaustive
  distribution. Individual plan candidates are not counted as starts.
- The render owner increments one reason counter only when the existing
  transition-start rule admits an automatic start while intelligent mode is
  enabled. Manual requests, disabled mode, merely staged/revised plans, and
  waiting for a successor do not count as attempts. Zero/one-frame promotion
  counts as a fallback start with zero actual overlap, not a phase-aligned fade.
- Runtime fallback distinguishes changed speed, revised rhythm snapshots, a
  successor no longer at its start or too short, a passed boundary, and a
  passed aligned boundary after the successor was not initially ready.
  An explicit seek clears the readiness observation. If multiple conditions
  conflict, report the first runtime guard; `OverlapChanged` is the residual
  guard for a plan not applied at its exact expected boundary. These are
  reported decisions, not fault severity.
- Previously counted aligned/fallback starts remain public and cumulative.
  The new reason counts sum to their total in a coherent snapshot. A separate
  detailed trace records up to the latest 64 starts only while Basic-or-higher
  Audio diagnostic collection is enabled. Its entries contain reason, exact
  configured/actual overlap and source frame coordinates, outgoing speed,
  time since trace publication, readiness observation, plan-local BPMs,
  matched beat count, mean/maximum phase error, heuristic score, and
  accepted-versus-machine provenance. No plan means blank planned fields;
  a stale/rejected retained plan's metrics are not claimed as executed
  alignment. An aligned start is not a transition-completion or acoustic
  outcome measurement.
- A preallocated fixed-size numeric history (64 structs plus 19 counters) is
  independent of queue length and audio duration. Only an actual start writes
  it. The audio writer never waits for readers, invokes a report/logger, retains
  a track or waveform in the trace, performs I/O, or allocates trace entries.
  A sequence stamp lets non-render consumers copy coherent counters and
  history. Clearing Audio diagnostics excludes prior detailed entries via a
  monotonic watermark; lifetime operational counters are preserved.
- An unbounded event list or per-block logging would be unnecessary for
  infrequent transitions and could disturb rendering. A last-event-only
  snapshot would discard useful pair evidence after a burst. The bounded
  trace is the intermediate choice. New allocation and concurrent-reader
  tests guard that design; full render timing/device acceptance is still open.

## Diagnostic archive

Existing `configuration.json` includes the original counts plus
`intelligentAutoMixReason.<reason>` counters, explicit lifetime scope,
trace schema (1), count, cleared-through and retained size. For an
Audio-inclusive, unfiltered current-session diagnostic export,
`audio/intelligent-automix-starts.csv` contains the bounded numeric snapshot,
with SHA-256 and length in the existing archive manifest. It is not a journal
event stream; its rows are not added to the journal's event count.
Filtered exports for another session, date, track, operation, capture, or
errors-only do not include the full-session trace. Track-only reports do not
include it either. The archive still describes runtime configuration at
export time; the counters are not scoped to the selected historical journal.
No track IDs, titles, paths, audio samples, or personal fields occur in the
trace. Other existing report consent rules remain unchanged.

## Reproducible bounded audit

```sh
python tools/rhythm/audit_automix_trace.py LavPulse_Diagnostics.zip
python -m unittest discover -s tools/rhythm -p test_audit_automix_trace.py -v
```

The standard-library offline audit verifies archive inventory bytes/hash,
trace/counter consistency, sequence/retention bounds, known reason codes,
the supported numeric tempo/phase gates, and exact outgoing-tail/incoming-zero
geometry for actual aligned starts. A deliberately scoped export with no
trace reports counters only; it is not misrepresented as fully audited.
Eight focused synthetic-fixture tests passed locally (valid alignment,
missing-grid fallback, counts-only export, phase/geometry contradiction,
inventory tampering, invalid outcome totals, and concise rejection of an
older archive without a trace schema). The historical user archive
`LavPulse_Diagnostics_20261231_022802.zip` predates schema 1 and cannot
be audited with this tool; that absence is not evidence of zero starts.

New C# checks cover planner gate reasons, no counts from replanning/manual
requests, actual aligned and fallback boundaries (missing rhythm, stale
acceptance, changed speed, seek), accepted provenance after reset, bounded
history/overwrite, concurrent coherent readers, disabled collection,
clearing/resume, warm writer allocations and archive hashing/scope.
The local environment lacks a .NET SDK, so those checks await CI. A
controllable successor-readiness interruption and native Windows/Android
render traces remain necessary for device acceptance.

## Remaining R15 scope and next step

This is a deterministic audit of the saved numeric transition decision
evidence, not a reconstruction of competing candidate grids, the PCM
pipeline, actual output latency, harmonic content, or listening quality.
The trace omits track identity and individual beat-frame evidence by design.
Broader R15 analyzer replay within retained intermediate rhythm/tonal/
structure features, independently labeled current-revision corpora,
recovery/resource runs, and practical/native/perceptual verification remain
open. Do not treat the R15 contract as fully accepted, tune thresholds
from these fixtures, or promote experimental classifiers. Next: collect
fresh current-revision diagnostics and extend bounded independent R16
evaluation on grouped data, then R17 acceptance.
