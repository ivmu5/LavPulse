# R03 / RES-001: persisted compute budget

The new compute-budget preference describes managed compute admissions, not OS or CLR thread count. Zero is automatic. A manual selection is limited at runtime by the available logical processors and is not capped at eight. The stored request is retained across machines. The automatic policy preserves the historical conservative scan envelope (at most eight ordinary lanes) plus a preparation reserve, pending native measurements.

For existing installs without a new key, the old analysis-parallelism setting migrates from N scans to N+1 total lanes; zero remains automatic. At the minimum budget of one, one ordinary job and one reserved PCM preparation may coexist to prevent background starvation. Lowering a budget drains already-admitted work rather than cancelling it. Existing legacy keys are retained but no longer updated. New preference values take precedence. Corrupt new values fall back to auto.

The interim settings control uses the existing selector for up to eight choices and a numeric input for larger devices; the final shared adaptive grid and section organization are R05/R06. The budget is applied on settings confirmation without restarting the current scan. Existing diagnostics keep analysisParallelism for older readers and expose requested/effective budget and ordinary admission counters.

The scope of coordinated work is still partial: imports beyond tag parsing, indexing, compression/export, cache maintenance and other background compute paths are not all governed by this policy. No native throughput, frame-time or audio starvation measurements are claimed.
