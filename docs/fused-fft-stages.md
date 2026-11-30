# Fused FFT stages

Pairs of radix-two stages share the intermediate butterflies in registers or locals. Each group loads four values and stores only the four results of both stages. Twiddle coefficients, bit-reversed inputs, and each butterfly's arithmetic follow the original sequence. An odd number of stages ends with the original single radix-two pass.

The tonal analyzer uses the shared plan with its own input clock, window, and band layout. FFT parity checks compare the complete complex output as bytes for all analysis sizes and several small transforms.

## Объединение стадий FFT

Две стадии radix-2 обрабатываются вместе. Для группы сначала загружаются четыре значения, промежуточные результаты остаются в локальных переменных, а в массив записываются только четыре новых значения. Коэффициенты, порядок перестановки и арифметика каждой бабочки соответствуют исходному алгоритму. При нечётном числе стадий в конце выполняется отдельная стадия radix-2.

Тональный анализатор использует общий вычислительный план со своей частотой, окном и частотными диапазонами. Регрессии сравнивают все комплексные коэффициенты побайтно для всех используемых размеров и малых преобразований.

## Master spectrum / Мастер-спектр

The master spectrum and offline analysis use one immutable radix-two plan type. The standard display dimensions share one plan. Every mixer keeps independent PCM, windowing and transform scratch. The existing packed stereo spectrum layout, window center, hop and amplitude are preserved. On the paired synthetic Linux x64 run over 2,200 consecutive 4,096-point spectra, all 48 output bands matched bit by bit in every window. The median FFT and level-read series went from 149.65 to 117.85 ms. Warm mixer construction allocated 49,208 fewer bytes per instance. These measurements cover managed computation rather than system presentation.

Мастер-спектр использует общий неизменяемый план FFT. У каждого микшера остаются свои рабочие массивы. Координаты окон, полосы и амплитуды прежние. На стенде по всему выходу совпал SHA‑256. Время Canvas и задержки Android измеряются отдельно.
