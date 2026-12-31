# R02B / R03 — measured regression and confidence audit

The R01/R02 implementation merged in #361 (master
`60b70f89d131f5427ff8abd2b3c9cece1d34dc9c`); its fast build passed.
The following **older analyzer revisions** were measured from two user-supplied
diagnostic exports on December 31, 2026. They are fresh-on-export analyzer
results, not a new execution of master. No original recordings, annotation
rows, local paths, private track identities or complete reports are committed.

## Sparse manual feedback — reproducible regression proxy

```sh
python tools/rhythm/report_regression.py /private/path/diagnostics.zip
```

The reader verifies the nested track report's declared byte size and SHA-256,
validates trace schema 18, track identity, sample rate, frame bounds and
ordering, and retains separate analyzer revisions. It reads ZIP members without
extracting them into filesystem paths. The current reader intentionally
supports the schema and grid outcomes of these exports, not all historic formats.

Only effective manual taps are used; fewer than four taps excludes a track.
Observation runs split at gaps above two seconds. At both tolerances, only
predictions inside run envelopes padded by 180 ms are counted. The same
one-to-one sparse matcher and identical support are used for each method.
Candidate comparisons use only tracks where that candidate is present, with
paired confirmed results. All F1 values below are track-macro averages.

| Cohort / method | Tracks | Effective taps | F1 70 ms | F1 180 ms |
| --- | ---: | ---: | ---: | ---: |
| Windows confirmed | 14 | 1,008 | .5994 | .8933 |
| Windows joint candidate | 14 | 1,008 | .5387 | .7709 |
| Windows adapted | 14 | 1,008 | .7557 | .9912 |
| Android confirmed | 41 of 44 | 2,839 | .3213 | .6104 |
| Android joint candidate | 41 | 2,839 | .3433 | .7505 |
| Android confirmed (paired subset) | 40 | 2,828 | .3111 | .6007 |
| Android adapted (paired subset) | 40 | 2,828 | .5553 | .9122 |

Windows analyzer `2bcc26b7932c5958df884d2118f94b148efc9cc8`;
Android analyzer `1eb8400c3b98e0deab8f73edf6fc34b5da72131a`.
The two distributions cannot be used as evidence of a platform difference.
The recordings, app versions, tap precision and coverage differ.
Adapted grids have already seen the user feedback: their improvement measures
feedback fit, not independent generalization. Joint does not consistently win,
so it is not promoted.

## Whole-track generated-pack regression

The Windows diagnostic includes 14 of the 15 previously generated MP3
fixtures, matched by SHA-256 of exact encoded bytes to report recording IDs.
All 14 use fresh analysis at export, NLayer, trace schema 18, and 48 kHz.
The missing fixture is the negative no-beat control. Android has no
content-hash matches with this pack. Neither cohort is an independent holdout.

```sh
python tools/rhythm/synthetic_report_regression.py /private/path/generated-pack.zip \
  /private/path/windows-diagnostics.zip --offset-source-samples 1105 --verify-mp3-clock
```

The generated references are on the gapless source clock (44.1 kHz). ffprobe
reports 1,105 skipped source samples at the first MP3 packet in all 14 files.
The report's decoded frame count in all 14 equals the ceiling of the full
encoded packet duration resampled to 48 kHz. Hence show both zero offset and
a fixed +1,105-source-sample (~25.057 ms) offset, selected from packet metadata,
not fit to beat predictions. Frame counts do not prove the waveform starting
sample; treat the aligned figures as conditional until PCM alignment is
measured directly. File sizes and packet clocks are not a decoder fix.

| Metric | Raw source clock | Metadata-based fixed offset |
| --- | ---: | ---: |
| Confirmed beat macro F1 ±20 ms | .3095 | .8071 |
| Confirmed beat macro F1 ±30 ms | .7275 | .8250 |
| Confirmed beat macro F1 ±50 ms | .8419 | .8413 |
| Confirmed beat macro F1 ±70 ms | .8489 | .8558 |
| Confirmed beat micro F1 ±70 ms | .8833 | .8895 |
| Downbeat macro F1 ±70 ms | .4225 | .4269 |
| Matched beat mean absolute residual (ms) | 20.08 | 9.27 |
| Matched beat P95 absolute residual (ms) | 34.56 | 19.50 |
| Matched beat P99 absolute residual (ms) | 47.33 | 53.16 |

Across 14 recordings: 2,012 reference beats, 1,862 confirmed beats,
512 reference downbeats and 282 exported downbeats. Strict global BPM
accuracy within ±4% is 10/14, octave-aware 12/14; local tempo within ±4%
145/193 labeled windows, estimated availability 193/193. This is a more
precise baseline than manual taps but is still a small, exposed synthetic
corpus. The gap between beat and downbeat performance and the remaining
tempo-octave errors prioritize future R04–R06 evaluation. No continuity
metrics from mir_eval or negative-control acceptance are claimed.

## R03 — descriptive reliability before calibration

The new confidence audit reports fixed score bins [0, .2), [.2, .4), [.4, .6),
[.6, .8), [.8, 1], observed success frequency, labeled/scored/missing counts,
and failures in the highest bin. The 0.8 F1 success event at 70 ms is an
explicit reporting convention, NOT a production threshold.

| Heuristic rhythm score | Windows event successes / tracks | Android event successes / tracks |
| --- | ---: | ---: |
| [0, .2) | 0 / 0 | 0 / 0 |
| [.2, .4) | 0 / 0 | 0 / 5 |
| [.4, .6) | 2 / 6 | 2 / 32 |
| [.6, .8) | 2 / 6 | 0 / 4 |
| [.8, 1] | 2 / 2 | 0 / 0 |

An Android score above .6 did not imply agreement with manual taps in this
small sample. A lack of observations above .8 is not evidence that the high
confidence tail is safe. Manual taps measure only partial coverage and carry
timing and metrical ambiguity.

For whole-track baseline exports, `score_baseline.py` now separately reports
grid F1 success, stable global BPM (±4%, only when ≥90% of reference intervals
fall within ±4% of their median), exact key, and downbeat F1 success. Global BPM
uses the shared rhythm score and is labeled accordingly. Downbeat score is
unavailable in this adapter: its labeled outcomes are counted without borrowing
rhythm confidence. Synthetic and independently annotated sources are separated.
Missing estimates remain misses for nonempty references; empty reference
controls remain separate negative-control results.

No Brier/ECE or calibrated probability is claimed: these are existing
heuristic scores, not calibrated forecasts, and the exposed regression set is
not an independent validation set. Dedicated local beat, phase, meter,
structural and hypothesis-margin reliability, group-aware held-out
calibration, and abstention policy still require evidence. No production code,
cache schema, public API or package/version was changed.

The exact synthetic reference also shows that the shared rhythm score does
not monotonically predict success: the three populated bins contain 5/6,
3/6 and 2/2 successful grid cases, respectively; stable global tempo target
successes in those bins are 5/5, 2/5 and 2/2 (12 stable reference tracks).
The raw and fixed-offset variants agree on those success events. Sample
sizes are too small for probability claims.

## Resource observations (historical, not acceptance gates)

Windows: 14 tracks, 852.38 s audio / 52.35 s export analysis (16.28× real-time);
Android: 44 tracks, 130.67 min audio / 54.68 min (2.39×).
One Android outlier spent ~434.55 s in inline loudness while the app had a
background interval; excluding it gives ~2.73×. Do not infer DSP cost from this
outlier without controlled foreground replay. Android report also records two
unobserved file-not-found task exceptions and a working-set increase over a
long session. Root cause and leak status remain unproven.

## Verification and next gate

- Run `python -m unittest test_baseline_corpus test_confidence_audit
  test_report_regression test_synthetic_report_regression` from `tools/rhythm` with NumPy available for report
  tests. CI runs the two pure-standard-library contract suites.
- Both private uploaded archives replayed successfully, and the synthetic MP3
  replay was independently reproduced with ffprobe clock verification. Outputs contain only
  aggregate measurements and analyzer revision.
- Full scorer tests need the existing research dependencies (including
  mir_eval); they were not executable in the local workspace. No .NET SDK
  available locally.
- Obtain fresh current-master run using R02 portable exporter; repeat resource
  runs and include the negative control. Use independent grouped dev and
  untouched validation groups before changing confidence or promoting rhythm
  hypotheses. Synthetic cases and sparse taps remain regression-only evidence.
