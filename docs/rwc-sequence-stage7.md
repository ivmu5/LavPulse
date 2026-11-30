# Beat sequence research / Исследование ритмических траекторий

The sequence experiment takes an existing RWC trace cache. The input has five audit-flux bands and three envelope-rise bands on a 100 Hz feature clock. It compares the same features and reference masks with a sparse linear observation model and a 4,730-parameter dilated TCN. The two outputs estimate beat support and conditional bar-start support. The scores use a weighted training loss and require separate calibration for probability decisions.

## Reproduce the study

Use Python 3.12 with NumPy 2.3.5, SciPy 1.17, scikit-learn 1.8, mir_eval 0.8.2, Numba 0.63.1 and PyTorch 2.9.1 CPU. Run from `tools/rhythm`. Build the numeric cache and grouping with the existing [RWC study](rwc-beat-study.md).

    python -m rwc_sequence.train_events /work/traces /work/split.json /work/models
    python -m rwc_sequence.evaluate /work/traces /work/split.json /work/models /work/results --part dev
    python -m rwc_sequence.freeze /work/results/dev_summary.json /work/models /work/results/frozen.json
    python -m rwc_sequence.evaluate /work/traces /work/split.json /work/models /work/results --part test --development-freeze /work/results/frozen.json
    python -m rwc_sequence.synthetic /work/results/synthetic.json
    python -m unittest test_rwc_sequence

The frozen development comparison tests +0.01 macro F1 at 70 ms against Joint with limits of −0.015 CMLc, −0.02 local tempo accuracy and −0.05 F1 in any RWC collection. Select the highest F1 among admissible paths. The historical 71-recording test is a known regression partition. Independent audio is evaluated with the frozen choice. The test entry checks the trained weight digests. Local model files stay outside the repository.

Run the evaluator with `--part train` to describe the training subset. Its scores are illustrative. After all three subsets, run `python -m rwc_sequence.calibrate /work/traces/index.json /work/results /work/results/calibration.json` to fit separate track-level calibrations for archived confirmed tempo, matched timing, and continuity. Their outcomes have separate denominators.

## Model and decoder

- Unknown track boundaries and long annotation gaps are masked. A Gaussian soft target models timestamp uncertainty. The bar-start head uses supervision around reference beats.
- Tempo guides use normalized local autocorrelation and Fourier periodicity, including distinct plausible tempo families. A second guide uses only the estimated intervals of an existing path. It lets the decoder place new beats without copying its beat phase.
- The beat-time DAG scores an entire path. A transition spans approximately one cycle of integrated local tempo. The bounded interval leads to complexity proportional to the number of eligible edges.
- Phase regularization solves a weighted tridiagonal system in integrated cycle coordinates. Large residual jumps mark explicit boundaries. The alternate constrained alignment can adopt acoustic proposals only at matched beat indices and within an interval-deformation limit.
- The meter experiment decodes cyclic positions in 2, 3, 4 and 6 beat bars. A change in meter may occur at a bar boundary. Downbeat scores depend on the quality of the input beat grid.
- Retrospective maxima use annotations to choose a path. They quantify the candidate pool only.

On the known 71-recording regression, the frozen path raised F1@70 ms from 0.6207 to 0.6788, with CMLc 0.3664 to 0.3591. The expanded retrospective candidate pool reached 0.8358. The independent GuitarSet run raised F1@70 ms from 0.5493 to 0.5828, with a grouped interval that includes zero and lower CMLc. This remains an offline experiment.

## Phase continuity experiments

`phase_evaluate` compares Joint, the previously frozen sequence decoder and two families anchored to the beat indices of Joint. The per-beat family searches offsets on a 0.04-cycle lattice, limits adjacent interval changes to 18%, and can require a minimum number of beats in a phase lane. It adds acoustic support, subtracts opposite-phase support and penalizes displacement. The segment family shares a 5 ms quantized offset across all beats in a segment, with at most a 20 ms change at a boundary. A global offset leaves all intervals exactly equal to those of the guide.

For `--family phase` or `--family segments`, fit the choice on development and save a new freeze file. Use the same family, model and freeze file on known regression and external recordings.

```bash
python -m rwc_sequence.phase_evaluate /work/traces /work/split.json /work/models/tcn.pt /work/phase-dev.json --cohort dev --family phase --freeze /work/phase-freeze.json
python -m rwc_sequence.phase_evaluate /work/traces /work/split.json /work/models/tcn.pt /work/phase-test.json --cohort test --family phase --freeze /work/phase-freeze.json
python -m unittest test_phase_continuity
```

The gate requires +0.01 macro F1 at 70 ms, with limits of −0.005 CMLc, −0.02 local tempo accuracy and −0.05 F1 in each development collection. If no candidate qualifies, the freeze records the highest CMLc candidate with `passed: false` for an exploratory replay. The duration metrics separately report longest matched run, total duration of matched runs and intervals with a half-period phase offset at a compatible tempo. The exact state search agrees with exhaustive enumeration on small test cases.

| Data | Tracks | Joint F1 / CMLc | Frozen sequence F1 / CMLc | Per-beat refinement | Segment refinement |
|---|---:|---:|---:|---:|---:|
| RWC development | 65 | 0.7244 / 0.4497 | 0.7651 / 0.4413 | 0.7301 / 0.3806 | 0.7258 / 0.4498 |
| RWC known regression | 71 | 0.6207 / 0.3664 | 0.6788 / 0.3591 | 0.6280 / 0.3141 | 0.6219 / 0.3665 |
| Groove MIDI audio | 24 | 0.8008 / 0.6620 | 0.7999 / 0.5982 | 0.7765 / 0.4797 | 0.8005 / 0.6612 |
| ASAP piano audio | 12 | 0.5214 / 0.1322 | 0.6347 / 0.1547 | 0.5900 / 0.1243 | 0.5214 / 0.1322 |

Neither new family passed the development gate. The sequence decoder helps on this sample of expressive piano and loses continuity on the drummer sample. The Groove reference follows the nominal MIDI pulse. ASAP uses published performance-beat times for distinct works without clipped audio or uncertain beat labels. These samples cover different domains and have separate reporting. [Groove MIDI](https://magenta.tensorflow.org/datasets/groove) · [ASAP](https://github.com/fosfrancesco/asap-dataset) · [MAESTRO](https://magenta.tensorflow.org/datasets/maestro)

## Запуск и ограничения

Исследование обучается по группам RWC и сохраняет выбор по разработочной части до контрольного прогона. Эксперимент генерации использует вероятность доли и непрерывную координату темпа. Коррекция решается в этой координате, сохраняя измеренные изменения темпа. В отчёте есть F1 при 20, 30, 50, 70, 100 и 180 мс, интервалы bootstrap, CML/AML, локальный темп, фазовые ошибки и оценки начал тактов при наличии разметки.

Для оценки нового кандидата на свежей записи используйте сохранённый набор признаков 100 Гц и файл замороженной конфигурации. Сравните F1, непрерывность и темп. Подготовленные параметры TCN можно вывести для локальной проверки на C# командой `python -m rwc_sequence.export_weights /work/models/tcn.pt /work/local-tcn.json`. В приложении продолжает использоваться штатный анализ.

В дополнительных опытах перемещение отдельных долей заметно укорачивало серии совпадений, даже когда F1 росла. Общий сдвиг группы сохранял большинство интервалов и почти не менял F1. Обе семьи остались инструментами офлайн-оценки. Замороженный последовательный декодер показал выигрыш на 12 фортепианных записях и потерю непрерывности на 24 записях барабанов. В проверке использованы раздельные эталоны и группировка по произведению или барабанщику.

[GuitarSet](https://zenodo.org/records/3371780) · [RWC](https://zenodo.org/records/18656623) · [Beat continuity metrics](https://mir-eval.readthedocs.io/en/latest/api/beat.html)
