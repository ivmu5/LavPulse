# Replaying the RWC beat study / Воспроизведение эксперимента RWC

The study reads existing detailed RWC JSON reports. It compares saved paths and decodes bounded phase changes on the 48 kHz PCM clock using the exported 100 Hz features. Audio is unnecessary for this replay. Training and prediction run offline.

Install NumPy, SciPy, scikit-learn and mir_eval 0.8.2 in a research environment. The examples assume the current directory is `tools/rhythm`. Paths may be absolute. Use `metadata.csv` from the annotation commit recorded in the input manifest.

    python -m rwc_study.prepare --output /work/traces /data/rwc_1.zip /data/rwc_2.zip
    python -m rwc_study.study --data /work/traces --metadata /data/metadata.csv --output /work/scores
    python -m unittest test_rwc_study

Preparation verifies the detailed summaries against the manifest and checks the trace and grid clocks. It stages numeric traces locally to avoid repeatedly inflating the full export. The numeric traces retain reference beat times and are intended for local storage.

Grouping uses the pinned metadata, including related recordings, the same credited artist, exact audio hashes and instrumental versions of a work. Whole connected groups go into train, development or test. The development comparison selects the configuration before scoring the test partition. Reports include `split.json`, `frozen.json`, `test.json` and `test_tracks.json`. The scripts do not write model weights.

F1 counts all annotated and predicted beats at every tolerance, with one-to-one matches. Phase residuals minimize total absolute error among maximum matchings at 70 ms. Continuity follows mir_eval with a 5-second trim. The oracle uses references to choose the best archived path at 70 ms and provides an upper bound for that candidate pool at that tolerance.

The cascade selects an existing grid and then adjusts its phase. A smaller candidate pool scored better on development. The phase model uses local spectral and energy contexts to score beat positions. The smoothed decoder keeps the original beat count and bounds each shift. On the held-out 71 recordings the cascade improved macro F1@70 ms from 0.621 to 0.652, while CMLc changed from 0.366 to 0.341.

Укажите обе части подробного прогона и метаданные из той же ревизии разметки. Сценарий группирует варианты произведений и исполнителей до обучения, выбирает параметры на разработочной части и проверяет результат на отложенных группах. Отчёт содержит F1 при 30, 50, 70, 100 и 180 мс, фазовые ошибки, непрерывность, локальный темп и результаты по записям. Экспериментальные зависимости устанавливаются отдельно от приложения.

[Dataset and license](https://zenodo.org/records/18656623) · [RWC annotations](https://github.com/rwc-music/rwc-annotations) · [Continuity metrics](https://mir-eval.readthedocs.io/en/latest/api/beat.html)

## Resumable feature cache / Возобновляемый кэш признаков

    python -m rwc_study.prepare --resume --compressed --output /work/resumable /data/rwc_1.zip /data/rwc_2.zip
    python -m rwc_study.replay /work/resumable
    python -m unittest test_rwc_cache

Use the same arguments after interruption. A cache contract binds the workspace to the input archive digests and the numeric schema. It verifies each completed track's checkpoint and the checksum of its NPZ. Only damaged or incomplete tracks are repacked. The cache publishes its index after processing all declared tracks. Compression preserves the original floating-point bits and integer frame positions. Use a fresh cache directory for different inputs or a different encoding.

The index points to one immutable generation directory. A reader resolves the index and its arrays together through `read_cache`. Previously published generations stay available to readers. Legacy flat NPZ directories remain readable. Delete older generations only when no reader still has their index open. Standard reports supply arrays for metric replay. Full reports are required to use the spectral and envelope features. Summary supplies an inventory and archived scores without per-track arrays.

Кэш привязан к содержимому частей экспорта и версии числовой схемы. После прерывания повторите команду. Проверенные записи будут переиспользованы, а повреждённые и незавершённые таблицы — записаны заново. NPZ остаётся локальным исследовательским форматом.

Индекс выбирает одно неизменяемое поколение файлов. Уже запущенные эксперименты продолжают читать своё поколение после публикации нового индекса. Старый плоский кэш читается без преобразования. Для пересчёта совпадений подходит Standard, для акустических экспериментов требуется Full. Summary сохраняет инвентарь и готовые оценки.
