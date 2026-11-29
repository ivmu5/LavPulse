# Packed spectra for diagnostic tempo evidence

Two real onset bands occupy the real and imaginary parts of one complex FFT. For conjugate bins, the half-sum and half-difference recover the individual band spectra. The remaining odd band uses a half-length FFT of its even and odd samples. The zero and Nyquist bins use their real-valued endpoint identities.

Band powers still enter the normalized correlation and the unweighted Fourier tempogram in band order. Five active bands require two 4096-point forwards, one 2048-point forward and the shared 4096-point inverse. Empty bands are skipped. The frequency grid, windows, and PCM alignment are preserved. The original analysis graphs remain the comparison reference for floating-point roundoff.

## Упаковка полос диагностических признаков темпа

Две вещественные огибающие занимают действительную и мнимую части одного комплексного FFT. Полусумма и полуразность сопряжённых частотных отсчётов восстанавливают спектры отдельных полос. Оставшаяся полоса вычисляется преобразованием вдвое меньшей длины по чётным и нечётным отсчётам. Постоянная составляющая и частота Найквиста обрабатываются отдельными формулами.

Взвешенная автокорреляция и невзвешенная темпограмма получают мощности полос в исходном порядке. При пяти активных полосах выполняются два прямых FFT длины 4096, одно длины 2048 и одно общее обратное длины 4096. Нулевые полосы пропускаются. Частотная сетка, окна и привязка к PCM сохраняются.
