# Audit FIR filtering / FIR-фильтр аудиторского спектра

The decimator keeps its 63-tap filter, 31-frame delay, decimation factor and 100 Hz output clock. A mirrored history makes the wrapped stereo window contiguous. Portable vector lanes accumulate the same convolution with a scalar remainder and a scalar fallback.

The FFTs for the legacy spectrum and the audit spectrum use different input rates, window durations and center clocks. This change accelerates the FIR calculation before the audit FFT.

The Linux x64 benchmark used 52 GuitarSet WAV clips, four runs per variant in ABBA/BAAB order. The cold first clip of each process was excluded for timings. The audit spectral median was 57.05 ms before and 41.91 ms after. The median paired audit ratio was 0.734. All 1,315,616 exported audit/energy float32 values and the compared beat paths agreed on these clips. Reduction order can differ across vector widths, so tests also compare the convolution numerically.

Линейный буфер с продублированной границей позволяет векторизовать свёртку. Фильтр, задержка и координаты спектральных кадров сохранены. На GuitarSet общий медианный парный коэффициент времени составил 0,926. Физические замеры ARM64 остаются отдельной проверкой.

[GuitarSet](https://zenodo.org/records/3371780)
