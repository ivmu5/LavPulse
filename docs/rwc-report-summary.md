# RWC report summary / Компактная сводка RWC

Pass an RWC ZIP, several ZIP parts from one run, its unpacked run directory, or its manifest.json. The command reads exactly one manifest at the archive root or inside a folder. It also supports cancelled runs.

    python tools/rhythm/rwc_summary.py path/to/RWC_run.zip > RWC_summary.json
    python tools/rhythm/rwc_summary.py path/to/RWC_run_1.zip path/to/RWC_run_2.zip > RWC_summary.json
    python tools/rhythm/rwc_summary.py path/to/new.zip --baseline path/to/old.zip --path confirmed > RWC_comparison.json

The output includes macro and micro F1 at 50, 70 and 100 ms, precision, recall, shared prediction coverage, missing references and paths, and per-archive metrics. Zero-prediction tracks stay in the denominator. Pairing requires identical audio hashes, track keys and reference counts. Mismatched recorded annotation commits are rejected. When the commit is absent, same_annotation_commit is false and reference comparability requires separate confirmation. Timing ratios are shown only under matching manifest mode, runtime and OS. For a performance claim keep the same physical hardware and workload. The manifest data contains neither matched time pairs nor the full audio clocks, so it cannot establish detailed phase metrics.

Передайте один ZIP или несколько ZIP-частей одного прогона. Команда ищет единственный manifest.json, в том числе во вложенной папке, и читает его без распаковки диагностических таблиц. Для пересылки достаточно небольшого RWC_summary.json. При A/B учитываются общие треки с тем же SHA-256. Сводка отдельно учитывает отсутствие сетки и разметки.

[Dataset and terms](https://zenodo.org/records/18656623)
