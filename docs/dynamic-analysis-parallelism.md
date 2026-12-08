# R03 / WIN-002: live scan parallelism

The decoder admission policy in TrackAnalysisSlots remains the only source of the effective scan limit. TrackScanBatch receives a snapshot containing the current limit and its invalidation task. Both the notification scan and the legacy library scan use the same policy. Budget changes wake the batch without polling; reductions drain existing work rather than cancelling it. Actual decoder admission, PCM reservation, skip and stop remain unchanged.

This is the first R03 increment, not a global compute coordinator: thumbnail/metadata gates, optional helper accounting, import/export and I/O scheduling still require the RES-001 audit. The saved setting and CPU limits have deliberately not changed yet.

Native acceptance: begin a long scan with limit 1, set it to 3 while all workers are busy, then reduce to 1. Check active workers, progress, skip, stop, and playback continuity. Repeat with both scan entry points.
