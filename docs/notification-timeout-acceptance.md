# R09 — notification timeouts

Use the existing numeric input and its slider, exact entry, wheel step, reset and save/commit logic. Both settings support 3–60 seconds at one-second increments. Defaults remain 5 seconds for background compaction and 8 seconds for ordinary dismissal. Existing keys and the library host are unchanged. The host already reschedules current notification expiry on a timeout change.

Portable tests exercise all 58 values, independent persistence, old non-preset values, bounds and damaged preferences. Native acceptance: set 3/60, then 17/49, verify the background card compacts without cancelling work and ordinary cards dismiss, check a completed background operation returns to its existing rail, modify the values while notifications are present, save/restart, reset/cancel, and repeat on Windows/Android. No native timing or local build result is claimed.
