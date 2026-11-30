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

## Запуск и ограничения

Исследование обучается по группам RWC и сохраняет выбор по разработочной части до контрольного прогона. Эксперимент генерации использует вероятность доли и непрерывную координату темпа. Коррекция решается в этой координате, сохраняя измеренные изменения темпа. В отчёте есть F1 при 20, 30, 50, 70, 100 и 180 мс, интервалы bootstrap, CML/AML, локальный темп, фазовые ошибки и оценки начал тактов при наличии разметки.

Для оценки нового кандидата на свежей записи используйте сохранённый набор признаков 100 Гц и файл замороженной конфигурации. Сравните F1, непрерывность и темп. Подготовленные параметры TCN можно вывести для локальной проверки на C# командой `python -m rwc_sequence.export_weights /work/models/tcn.pt /work/local-tcn.json`. В приложении продолжает использоваться штатный анализ.

[GuitarSet](https://zenodo.org/records/3371780) · [RWC](https://zenodo.org/records/18656623) · [Beat continuity metrics](https://mir-eval.readthedocs.io/en/latest/api/beat.html)
