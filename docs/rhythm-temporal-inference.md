# Temporal beat inference / Нативный инференс музыкальных долей

The portable checks can run the FP32 TCN with locally exported weights and normalized audit features.

    dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --rhythm-sequence-infer /work/tcn.json /work/features /work/activations

The feature directory contains little-endian float32 files ending in f32, eight normalized values per row on the 100 Hz clock. Use the five locally normalized audit-flux bands followed by three normalized positive envelope differences. The output has two values per row in the same order as the trained beat and conditional downbeat heads. Use a fresh output directory. The replay prints elapsed milliseconds and managed allocations for inference, excluding file I/O.

The runner uses portable `Vector<float>` for the pointwise layers and two reusable scratch arrays per invocation. It retains 126 frames of context on both sides of each chunk. The six dilations are 1, 2, 4, 8, 16 and 32 with five taps each. This gives a 253-frame receptive field and exact agreement between full-block and chunked execution within the same build.

Нативный эксперимент принимает локально обученные веса версии 1. Проверки сравнивают целый и нарезанный проход, границы рецептивного поля, порядок каналов и отмену. Офлайн-вычисления запускаются только явной командой.

## Experimental beat-grid replay

The optional replay command runs inference, beat-path generation and phase regularization together:

```bash
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --rhythm-sequence-grid /work/tcn.json /work/features /work/grids
```

Generate each input using the offline audit features. Add a matching `.guide` file for each `.f32` file. The guide stores little-endian signed 64-bit PCM coordinates. The first coordinate is the exclusive end at 48,000 PCM frames per second, followed by strictly increasing guide beat positions in that domain. Each feature row represents 480 PCM frames. Use an empty output directory. A successful replay writes an observation file, a `.grid` file with signed 64-bit PCM positions for each output beat, and a `grid-format.json` schema marker after all records. Cancel with Ctrl+C. Start over in a fresh directory after cancellation.

The guide supplies the estimated local period. The generator finds a path over edges spanning 0.6–1.4 integrated cycles. The smoother solves a tridiagonal system on the path residuals. The decoder uses three pooled work arrays sized by feature-frame count and per-beat scratch storage. The replay accepts up to 1,000,000 feature frames per input. Fast oscillations and large tempo changes outside the guide's global interval filter remain limitations. The portable check covers a supported variable-tempo ramp, silent and invalid inputs, cancellation and concurrent replays. With fewer than five guide beats, the C# experiment can retain the supplied valid short guide. It delegates no independent tempo search.

The known RWC regression supplies 72 feature and guide pairs, including one recording without valid beat annotations. At the same observations the two runtimes return the same PCM positions for all 36,839 beats. Native TCN inference and decoding together differ by at most one PCM frame from Python.

On Linux x64 and .NET 10.0.11, four paired repetitions per build returned the same grids. Across 284 warmed measurements per build, pooling reduced median decoding allocations from 497,080 B to 39,688 B and P95 from 860,360 B to 108,416 B. Median decoder time was 2.90 / 2.75 ms and P99 was 13.06 / 7.95 ms. The times cover the decoder and exclude file I/O and TCN inference. The replay only runs by explicit command. The experiment has separate output files and does not apply or migrate music-library grids.

## Сквозная нативная проверка

Запустите команду `--rhythm-sequence-grid` с локальными весами, признаками 100 Гц и оценкой темпа от Joint. Файлы `.grid` содержат PCM-позиции долей и маркируются отдельной версией. Отмена возвращает код 130. После прерывания используйте новую выходную папку.

При одинаковых наблюдениях 36 839 PCM-позиций совпали с расчётом Python. Во всём тракте с нативным TCN максимальная разница составила один PCM-кадр. Пул снизил аллокации декодера на стенде Linux x64. Мобильное время, влияние на воспроизведение и AOT полной сборки приложения требуют измерений на устройствах. Результаты эксперимента хранятся отдельно от сеток приложения и пользовательских правок.
