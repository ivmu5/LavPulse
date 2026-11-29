# Fixed observation windows for offline rhythm evaluation

Manual taps cover selected parts of each track. Replay and the ranker split consecutive taps into separate observation runs when the gap exceeds two seconds. With the historical score, the tolerance also decides how far each run includes predictions at its edges. A wider tolerance can add an unmatched prediction and reduce F1 even when it adds no matched beats.

To compare several tolerances on the same prediction set, use `--rhythm-report-fixed-window` in the `Laveyana.Audio.Playback.Checks` command or `--fixed-observation-window` in `tools/rhythm/train_ranker.py`. Both pad each observed run by 180 ms at either edge and vary only the matching tolerance. Replay applies the same observation rule to its phase-null control. The ranker records `observation_padding_ms` in its result JSON. Keep these options consistent across training and evaluation reports. The historical commands remain available to reproduce earlier studies.

F1 still depends on annotation coverage and tapping accuracy. The results characterize the observed intervals. For standard continuity metrics, use excerpts with sufficiently complete continuous annotations.

## Фиксированное окно наблюдения

Ручная разметка покрывает отдельные участки трека. Replay и ранжировщик разделяют последовательность на участки при паузе между отметками больше двух секунд. В прежнем расчёте допуск также задавал границы отбора предсказанных долей. При его увеличении итоговый F1 мог падать из-за новой предсказанной доли без соответствующей отметки.

Для сравнения допусков на одной области измерения выберите `--rhythm-report-fixed-window` в `Laveyana.Audio.Playback.Checks` или `--fixed-observation-window` в `tools/rhythm/train_ranker.py`. Границы измерения расширяются на 180 мс с каждой стороны. Допуск определяет только сопоставление долей. Replay применяет те же границы в фазовом контрольном опыте. JSON ранжировщика содержит выбранный `observation_padding_ms`. Используйте одинаковый режим в сравниваемых отчётах.
