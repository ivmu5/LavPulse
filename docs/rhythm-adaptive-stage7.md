# Adaptive rhythm selection / Адаптивный выбор ритмической сетки

The offline experiment selects among Joint, Hybrid, the audit baseline and the frozen TCN sequence path. It reads a prepared RWC cache, the existing grouped split and locally trained weights. The gate uses acoustic agreement and grid consistency to estimate the benefit of computing the TCN path. Its training predictions come from five folds grouped by recording relationship. Development chooses a policy and freezes it before validation.

Run from `tools/rhythm`:

```bash
python -m rwc_sequence.crossfit /work/traces /work/split.json /work/oof
python -m rwc_sequence.adaptive_study /work/traces /work/split.json /work/models/tcn.pt /work/adaptive-dev.json --cohort dev --out-of-fold /work/oof --freeze /work/adaptive-freeze.json
python -m rwc_sequence.adaptive_study /work/traces /work/split.json /work/models/tcn.pt /work/adaptive-test.json --cohort test --freeze /work/adaptive-freeze.json
python -m rwc_sequence.repair_study /work/traces /work/split.json /work/models/tcn.pt /work/adaptive-freeze.json /work/repair-dev.json --cohort dev --freeze /work/repair-freeze.json
python -m rwc_sequence.selection_safety /work/traces /work/split.json /work/models/tcn.pt /work/adaptive-freeze.json /work/guard-dev.json /work/guard-freeze.json --cohort dev
python -m unittest test_rhythm_slips test_bracketed_repair test_selection_safety
```

For external recordings, supply the external inventory in place of the split and set `--cohort external`. The selection evaluator computes every control for paired scoring and estimates the conditional budget from the stages each policy would run. Timings are offline estimates. The reported TCN invocation fraction counts the routing decision. No model file is distributed with the tools.

| Cohort | Files | Joint F1@70 / CMLc | Full TCN F1@70 / CMLc | Adaptive F1@70 / CMLc |
|---|---:|---:|---:|---:|
| RWC development | 65 | 0.7244 / 0.4497 | 0.7651 / 0.4413 | 0.7755 / 0.5233 |
| RWC known regression | 71 | 0.6207 / 0.3664 | 0.6788 / 0.3591 | 0.6782 / 0.4252 |
| BRID | 30 | 0.8525 / 0.7802 | 0.8199 / 0.7149 | 0.8838 / 0.8132 |
| Candombe | 12 | 0.8496 / 0.7599 | 0.4818 / 0.1063 | 0.4818 / 0.1063 |
| Ballroom | 32 | 0.7775 / 0.5745 | 0.7925 / 0.5462 | 0.7327 / 0.5244 |

The local repair experiment freezes choices on development. A splice can replace a bounded interval between two agreed anchors after validating the beat count, boundary intervals, and alternate acoustic support. The protection and distribution-shift experiments keep Joint for some uncertain inputs, but both still lose continuity on Candombe. These results rule out automatic deployment of the tested policies.

The reference-only phase diagnostic partitions the time between the first and last annotated beats. Separate states cover missing predictions, tempo-family errors, offbeat lock and other phase errors. It reports episodes of at least three reference intervals, time to two consecutive correct intervals and the longest continuous correct span. The mixing measure tests fixed windows of 8, 16 and 32 annotated beats, with consecutive predicted beats and a 30 ms maximum drift after alignment. These measures are for evaluation when annotations exist.

## Воспроизведение и трактовка

Подготовьте признаки и разбиение по [инструкции исследования RWC](rwc-beat-study.md). Запустите команды выше из `tools/rhythm`. Пять обучающих прогонов не видят группы, на которых получают прогноз для обучения селектора. После выбора на 65 записях разработки используйте ту же конфигурацию на контрольных наборах. Архивируйте хеши входных весов, разбиения и конфигурации.

На 71 известной записи каскад сохранил F1 полного TCN и повысил CMLc с 0,3591 до 0,4252 при 27 вызовах TCN. На ранее не использованных записях результаты зависели от набора. На Candombe селектор отправил все 12 записей в TCN и потерял непрерывность. На Ballroom сокращённый вызов TCN также сопровождался потерями относительно Joint. Проверенные защитные механизмы пока не дают основания включать автоматический выбор в приложении.

Оценка непрерывности включает интервалы без предсказаний. Метрика сведения дополнительно измеряет долю окон по 8, 16 и 32 доли, выдержавших допуск 30 мс после начального совмещения. Фазовые срывы и метрика сведения используют эталонную разметку и служат для исследовательской оценки.
