# SIMD crossfade mixing

Each lane processes one sample of an independent stereo frame. Two adjacent lanes receive the same frame progress. The mirrored rational weights and square-root normalization are evaluated in the original single-precision order. Partial vectors and runtimes without acceleration use the scalar curve.

Regression checks compare PCM bits across endpoints, short and partial blocks, intermediate offsets, and the full 12-second fade range. The benchmark measures the mixing kernel with input already in memory. File reads and device scheduling use their separate playback paths.

## Векторное смешивание при кроссфейде

Векторные линии обрабатывают независимые стереокадры. Левый и правый отсчёт получают одинаковое положение в огибающей. Гиперболические коэффициенты и нормализация по квадратному корню вычисляются в прежнем порядке single precision. Остаток блока и исполнение без ускорения используют скалярную кривую.

Регрессии побитово сравнивают PCM на концах огибающей, коротких блоках, остатках и промежуточных позициях вплоть до 12 секунд. Замер вычислительного ядра выполняется с готовыми входными буферами. Чтение файлов и выдача устройству относятся к другим этапам.
