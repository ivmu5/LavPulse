# Stage 17A–17B — module boundary audit

Baseline: `6dc9aa89619a9d08f62be8cc6582ae8c023f1ced` (16B merge).

## Findings and changes

- The project-reference graph is acyclic. Independent audio projects do not
  depend on the Playback composition layer, product UI or native application.
  The previous catalog tracked 17 modules but omitted Audio core and Playback
  itself; direct consumers were also missing from several entries. Register
  all 19 audio projects, including their check/contract roots; list concrete
  projects using shared props and retain useful transitive consumers.
- Add a conservative offline catalog/graph check with synthetic regressions
  and run it in fast CI. Check actual local references, imported props,
  solution/check registration, cycles, direct consumers, isolation and hidden
  audio/UI package dependencies. It includes conditional local edges, but is
  not a substitute for MSBuild evaluation or platform builds.
- Encoded analysis rejects native-only selections without a platform decoder
  before opening/copying. The Playback adapter uses the same validation rule.
  Source staging uses one exclusive DeleteOnClose helper for analysis and
  metadata while preserving the previous tag/stream behaviors. Added
  pre-cancellation and unsupported-source tests.
- Update Decoding, Metadata and Rhythm contracts to reflect 16B and the
  already merged BeatGrid PR #335. Keep legacy namespaces and type forwards;
  a legacy namespace is not an assembly reference. Retain friend grants for
  native decoder and diagnostic trace access. Do not remove other grants
  solely on a potentially stale search index; acceptance build is required.
- Add a standalone Audio core smoke check of PCM format/conversion, mixer
  behavior and dependency isolation. Existing Playback checks remain the
  composition acceptance suite. No release, package or persisted-data change.

## Verification

Run the fast check:

`python3 .github/scripts/check-module-graph.py`

The reviewed GitHub project/props snapshot (including solution and tools)
contains 45 local projects, 19 audio modules and 91 local project edges after
adding the independent core check. Exact project graph/CI verification runs
against the full checkout in Actions. This is static verification, not
evidence of successful compilation or performance. Stage 17C must verify the
actual .NET standalone and consumer checks, API compatibility, and native
acceptance where applicable; stage 17D finalizes independent usage guidance.

## Follow-up

See [17C–17D acceptance and independent usage](audio-module-acceptance.md)
for the full module selection table, source examples, API manifest checks,
baseline comparison and explicit runtime/native acceptance status.
