# R03 / RES-001: shared library compute admission

The existing TrackAnalysisSlots now accounts for scans, additional preparation lanes, the optional key-analysis helper and thumbnail generation together. One preparation lane is reserved outside the ordinary budget, even during a live budget reduction. All ordinary requests share FIFO admission; the existing bounded preparation priority burst is preserved. Auxiliary leases are idempotent and use the existing cancellation path.

The thumbnail semaphore remains a separate memory/native image limit (two); it is acquired before compute admission, and no decoder or compute lease waits for a thumbnail semaphore. Decode requests do not depend on thumbnail completion. Aggregated counters are included in the existing diagnostics sample rather than logging each acquisition.

This is a partial RES-001 implementation. The legacy saved analysis setting and its CPU ceiling are unchanged until the broader budget migration. Metadata I/O and parsing are currently mixed in a single method; splitting the parse/compute portion from asynchronous copying, scheduling imports, exports and other background work, and differentiating queue/user versus bulk scan priority remain open. No claims are made about measured native performance or audio starvation without device checks.

Native acceptance: repeat scans and playback during artwork-heavy queue scrolling, change the budget during active work, and inspect compute.admission counters along with PCM starvation and frame intervals. Verify that native memory remains bounded.
