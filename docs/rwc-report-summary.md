# RWC report summary / Компактная сводка RWC

Pass an RWC ZIP, several ZIP parts from one run, its unpacked run directory, or its manifest.json. The command reads exactly one manifest at the archive root or inside a folder. It also supports cancelled runs.

    python tools/rhythm/rwc_summary.py path/to/RWC_run.zip > RWC_summary.json
    python tools/rhythm/rwc_summary.py path/to/RWC_run_1.zip path/to/RWC_run_2.zip > RWC_summary.json
    python tools/rhythm/rwc_summary.py path/to/new.zip --baseline path/to/old.zip --path confirmed > RWC_comparison.json

The output includes macro and micro F1 at 50, 70 and 100 ms, precision, recall, shared prediction coverage, missing references and paths, and per-archive metrics. Zero-prediction tracks stay in the denominator. Pairing requires identical audio hashes, track keys and reference counts. Mismatched recorded annotation commits are rejected. When the commit is absent, same_annotation_commit is false and reference comparability requires separate confirmation. Timing ratios require matching analysis mode, runtime and OS and two freshly analyzed reports. Resumed reports can be paired for quality and report their analyzed and restored counts. For a performance claim keep the same physical hardware and workload.

Передайте один ZIP или несколько ZIP-частей одного прогона. Команда ищет единственный manifest.json, в том числе во вложенной папке, и читает его без распаковки диагностических таблиц. Для пересылки достаточно небольшого RWC_summary.json. При A/B учитываются общие треки с тем же SHA-256. Сводка отдельно учитывает отсутствие сетки и разметки.

[Dataset and terms](https://zenodo.org/records/18656623)

## Offline report reduction

Derive a smaller ZIP without reading audio or modifying the original report.

    python tools/rhythm/rwc_convert.py RWC_run_1.zip RWC_run_2.zip --mode summary --output RWC_summary.zip
    python tools/rhythm/rwc_convert.py RWC_run_1.zip RWC_run_2.zip --mode standard --output RWC_standard.zip

Summary keeps recording metadata and scores. Standard also keeps reference and candidate positions, rhythm sections and timings. Full feature traces remain in the source. The original analysis mode is retained, so changing report detail does not change the recorded analysis time. Use `--missing-as-empty` in the summary CLI to count an absent path as zero predictions. The converter preserves the original reference domain and the comparison CLI rejects a strict/clipped pair.

Detail names are resolved from the run manifest. Both `0001.json` and `RWC_C001.json` are supported. Each declared detail must occur once across all supplied parts for Standard output, with a matching embedded summary. Summary conversion can use the manifest part alone.

## Сокращение готовых отчётов

Конвертер создаёт Summary или Standard из готовых ZIP с прежними оценками, хешами аудио и режимом эталона. Standard сохраняет сетки для повторного подсчёта метрик. Подробные признаки остаются в исходном Full. Режим строгой оценки и отсечение хвостовых отметок сравниваются отдельными прогонами.

Имена деталей берутся из манифеста. Поддерживаются прежние числовые имена и имена записей возобновляемого прогона. Для Standard нужны все объявленные части. Для Summary достаточно части с манифестом. Сравнение качества поддерживает возобновлённые прогоны, а сравнение скорости использует свежий анализ.
