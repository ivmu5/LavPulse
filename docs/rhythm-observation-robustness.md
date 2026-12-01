# Temporal observation robustness / Устойчивость временных признаков

This research entry tests the existing 4,730-parameter network on the fixed RWC development partition. It compares edge masking, training-time loss of short regions, feature attenuation, added feature noise, missing attacks and coefficient storage precision. The decoder and its tempo guide are held fixed. The corruptions are applied to cached features. They do not measure degradation from a different WAV decoder or a noisy microphone.

```bash
cd tools/rhythm
python -m rwc_sequence.observation_study /work/traces /work/split.json /work/models/tcn.pt /work/observation-dev.json
python -m unittest test_observation_boundaries
```

| Development variant | Clean F1@70 | Attenuated | Missing attacks | Feature noise |
|---|---:|---:|---:|---:|
| Original FP32 | 0.7651 | 0.7652 | 0.7598 | 0.7601 |
| FP16 coefficient storage | 0.7651 | 0.7652 | 0.7598 | 0.7601 |
| INT8 row-wise storage | 0.7650 | 0.7650 | 0.7595 | 0.7602 |
| Masked boundary training | 0.7649 | 0.7651 | 0.7590 | 0.7601 |
| Masked boundary and dropped attack region | 0.7668 | 0.7668 | 0.7622 | 0.7619 |

Coefficient storage variants are restored to FP32 before inference. They do not measure a hardware FP16 or INT8 kernel. The most promising training adjustment gained 0.0017 clean F1@70 on development and lowered beat activation average precision, from 0.4640 to 0.4561. The trial does not qualify a new network for release.

## Русская версия

Скрипт использует локальные веса и разбиение RWC. Проверка сравнивает вычисление на реальном краю композиции и в дополненном батче с маской после каждого временного слоя. Искусственное ослабление, шум и исчезновение атак меняют признаки, сохраняя исходные отметки времени. FP16 и INT8 меняют представление коэффициентов и восстанавливают FP32 перед расчётом. Измерение независимого качества, производительности и энергопотребления такого представления ещё требуется.
