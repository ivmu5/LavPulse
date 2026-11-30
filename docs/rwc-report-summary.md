# RWC report summary / Компактная сводка RWC

Use the command with a local RWC ZIP, its unpacked run directory or its manifest.json. It reads the manifest, including a cancelled run, without unpacking or reading feature traces.

    python tools/rhythm/rwc_summary.py path/to/RWC_run.zip > RWC_summary.json
    python tools/rhythm/rwc_summary.py path/to/new.zip --baseline path/to/old.zip --path confirmed > RWC_comparison.json

The output includes macro and micro F1 at 50, 70 and 100 ms, precision, recall, shared prediction coverage, missing references and paths, and per-archive metrics. Zero-prediction tracks stay in the denominator. Pairing requires identical audio hashes, track keys and reference counts. Mismatched recorded annotation commits are rejected. When the commit is absent, same_annotation_commit is false and reference comparability requires separate confirmation. Timing ratios are shown only under matching manifest mode, runtime and OS. For a performance claim keep the same physical hardware and workload. The manifest data contains neither matched time pairs nor the full audio clocks, so it cannot establish detailed phase metrics.

Команда принимает готовый ZIP и читает только manifest.json. Для пересылки достаточно небольшого RWC_summary.json. Исходный отчёт остаётся на диске. При A/B учитываются общие треки с тем же SHA-256. Метрики отказа и отсутствия разметки указаны отдельно. Ветка research/rwc-benchmark и данные RWC для этой команды не изменяются.

[Dataset and terms](https://zenodo.org/records/18656623)
