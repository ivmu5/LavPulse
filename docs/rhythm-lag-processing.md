# Ordered rhythm autocorrelation

The long-window periodicity and spectral hypothesis paths center each band once per window. Nearby lags occupy separate SIMD lanes. Each lane adds products in the original sample order. The short tails and the portable fallback use scalar arithmetic. The established interpolation, normalization and evidence thresholds apply to the resulting dot products.

Tests compare the double-precision bit patterns with scalar dot products at several lengths and starting lags. They exercise full SIMD groups and partial tails. Small window scratch uses the stack, and larger windows retain the supported heap path.

## Автокорреляция ритмических признаков

Длинные окна оценки периодичности и спектральные гипотезы центрируют каждую полосу один раз. Соседние задержки распределяются по независимым SIMD-линиям. В каждой линии произведения суммируются в прежнем порядке отсчётов. Остатки и переносимый путь используют скалярный подсчёт. Нормализация, интерполяция и пороги применяются к вычисленным скалярным произведениям.

Тест сравнивает побитовые представления со скалярным расчётом на разных длинах и задержках. Проверяются полные группы и остатки. Для коротких окон рабочие буферы размещаются в стеке, для больших сохраняется путь с выделением в куче.
