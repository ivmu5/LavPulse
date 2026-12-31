# Additional audio presentation delay

The output clock already compensates for queued PCM. Manual remains the default and preserves the stored calibration. Off removes only the additional delay. Automatic uses a route-scoped residual estimate when reliable, otherwise **zero residual** (the native playback head), plus the existing signed Auto correction, bounded to 0–1500 ms. The manual value is not an implicit Auto fallback and remains saved when switching modes. Windows WaveOut and Apple currently expose a position but not a verified residual in this implementation; Auto uses that position plus the explicit correction.

Android checks route identity at most once per second; query timestamps at that frequency during convergence and once per ten seconds on a stable or persistently unsupported route. Compare the playback head against the timestamp projected to System.nanoTime using the signed 32-bit modular difference. Three advancing observations on the same route form a sliding median; an isolated dropout retains the previous estimate briefly, while repeated failures discard it. A known route change, output replacement or window suspension resets the estimate, and late reads from the old output/window generation are ignored. The source remains an estimate, not measured acoustic latency or codec latency.

While playback runs, corrections converge by at most one quarter of actual output-clock progress. The shared presentation history feeds decks and spectrum, so increasing delay does not rewind the presented timeline or freeze the spectrum to catch up with an abruptly shifted target. Reducing delay catches up gradually. This affects visualization only; the rendered PCM, queue transport and mixing logic are unchanged. Existing immediate library APIs retain their semantics. A 1500 ms change may take up to six seconds of progressing output to settle. The source label shows the estimated residual; exports record manual setting, mode, correction, estimate, target and effective compensation separately. New manual beat taps record the effective additional compensation at capture time.

Native validation is still required: compare recorded impulses against screen playback on the actual device (wired, speaker, Bluetooth, Windows), switch Manual/Auto/Off during stable playback and crossfade, change output route, pause/seek, suspend/resume and measure settling. Do not equate reported timestamp or buffer size with acoustic latency.

References:
- https://developer.android.com/reference/android/media/AudioTrack#getTimestamp(android.media.AudioTimestamp)
- https://learn.microsoft.com/windows/win32/api/mmeapi/nf-mmeapi-waveoutgetposition

Portable regressions cover migration, mode resolution and bounds, stale timestamps and wrap, median and route invalidation, convergence, stopped clocks, sub-block reports and legacy immediate delay. Native device acceptance and new CI pending.
