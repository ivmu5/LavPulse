# Phase, tempo and meter hypotheses / Гипотезы фазы, темпа и размера

This work adds three offline experiments on the Stage 7 RWC cache. The phase experiment keeps diverse seeds and the K best paths for each state. Alternative period families preserve integer subdivisions and multiples. The bar experiment scores complete bar transitions in a semi-Markov model, including sizes of two through seven beats. The tempo-guide experiment screens outlier intervals against a sliding median before interpolation.

```bash
cd tools/rhythm
python -m rwc_sequence.lane_study /work/traces /work/split.json /work/models/tcn.pt /work/lanes-dev.json --cohort dev --freeze /work/lanes-freeze.json --previous-tracks /work/previous/dev_tracks.json
python -m rwc_sequence.meter_study /work/traces /work/split.json /work/models/tcn.pt /work/meter-dev.json --cohort dev --freeze /work/meter-freeze.json
python -m rwc_sequence.tempo_guide_study /work/traces /work/split.json /work/models/tcn.pt /work/guide-dev.json /work/guide-freeze.json --cohort dev
python -m unittest test_phase_lanes test_beat_bars test_tempo_guide
```

The phase lattice keeps local offsets around each seed. Integrated tempo converts the time axis to cycle coordinates. Bounded transitions penalize changes between offsets and the exact search keeps the K highest predecessors per destination. Exhaustive enumeration checks the ranking on short paths. Regularized bar transitions score the onset at a candidate boundary, subtract a skipped-boundary opportunity cost and penalize meter changes. An oracle input using annotated beats measures how much onset-of-bar quality depends on the upstream grid.

| Result | Previous | Experiment |
|---|---:|---:|
| Full RWC retrospective maximum F1@70, 325 valid records | 0.8498 | 0.8574 |
| RWC development automatic phase ranker F1@70 | TCN 0.7651 | 0.7384 |
| RWC development bar-start F1@70 with reference beats | 0.6975 | 0.6778 |
| RWC development local tempo guide F1@70 | 0.7651 | 0.7655 |
| RWC development local tempo guide CMLc | 0.4413 | 0.4426 |

The retrospective maximum uses annotations and describes the expanded candidate pool. The automatic phase ranker, meter decoder, and local tempo gate did not pass their respective development criteria. A synthetic ramp from roughly 79 to 188 BPM exposes a specific issue in global median filtering. It replaces the correct initial period of 760 ms with 520 ms and emits 129 beats for 125 events. The local gate preserves all 125 events with 1.04 ms maximum error in this fixture. On music, the improvement was smaller than the frozen criterion.

## Воспроизведение и ограничения

На разработке команды создают неизменяемые файлы выбора. Для повторного прогона используйте тот же файл с `--cohort test` или `--cohort external`. Ранее рассчитанные кандидаты передаются через `--previous-tracks` только для оценки объединённого ретроспективного максимума. Результат не показывает качество автоматического выбора.

Фазовый поиск сохраняет несколько решений при слабых и конкурирующих акцентах. Декодер размера сравнивает целые такты и меняет размер только на их границах. Локальная очистка периода умеет сохранять плавную смену темпа в синтетическом примере, но не показала порогового улучшения на музыкальной разработочной выборке. Эксперименты не входят в штатный механизм приложения.
