# Fused FFT stages

Pairs of radix-two stages share the intermediate butterflies in registers or locals. Each group loads four values and stores only the four results of both stages. Twiddle coefficients, bit-reversed inputs, and each butterfly's arithmetic follow the original sequence. An odd number of stages ends with the original single radix-two pass.

The tonal analyzer uses the shared plan with its own input clock, window, and band layout. FFT parity checks compare the complete complex output as bytes for all analysis sizes and several small transforms.

## Объединение стадий FFT

Две стадии radix-2 обрабатываются вместе. Для группы сначала загружаются четыре значения, промежуточные результаты остаются в локальных переменных, а в массив записываются только четыре новых значения. Коэффициенты, порядок перестановки и арифметика каждой бабочки соответствуют исходному алгоритму. При нечётном числе стадий в конце выполняется отдельная стадия radix-2.

Тональный анализатор использует общий вычислительный план со своей частотой, окном и частотными диапазонами. Регрессии сравнивают все комплексные коэффициенты побайтно для всех используемых размеров и малых преобразований.
