# LavPulse performance benchmarks

Run from the repository root with .NET 10 in Release mode.

```sh
dotnet run --project tools/benchmark/LavPulse.Benchmarks.csproj -c Release -- all
```

Choose `tempo`, `equalizer`, `queue`, `analysis` or `archive` to isolate a scenario in a fresh process. The input is generated with fixed seeds. The CSV includes latency percentiles, allocation and GC counters, process peak working set, throughput, real-time factor, ZIP size and a result hash where applicable. Hashes are intended for comparisons on the same platform and runtime. For ZIPs the hash covers decompressed entry contents other than build metadata.

The `fft` scenario measures the shared radix-two kernel at 512, 2048, 4096 and 8192 points. `audit` starts from generated, variable-tempo envelopes. `crossfade` measures only the mixing kernel. `mixer` exercises two or four PCM inputs at the shared sample rate. `queue` also includes a deterministic seek workload. CSV includes the maximum observed duration. Audio checksums cover 4096 replayed blocks from a fresh state. Validation and hashing run outside the timed section.

Build the same harness against each checked-out revision. Pass an absolute source directory in `LavPulseSourceRoot` and different output directories for the two builds.

```sh
dotnet build tools/benchmark/LavPulse.Benchmarks.csproj -c Release -p:LavPulseSourceRoot=/path/to/baseline -o /tmp/lavpulse-before
dotnet /tmp/lavpulse-before/Laveyana.Audio.Playback.Checks.dll tempo > before.csv
```

Compare alternating runs with the same runtime, CPU affinity and tiered compilation settings. The sample count affects confidence in tail percentiles. The queue scenario measures reads from a warmed OS file cache. Report generation uses an in-memory ZIP. Device underruns, graphics frame time and battery use require measurements on the target device.

## Замеры производительности LavPulse

Команда выше запускает синтетические сценарии с фиксированными входами. Запуск отдельного сценария в новом процессе позволяет сравнить время, перцентили, аллокации, GC, пиковую память процесса и скорость обработки. Для анализа и аудиоблоков указывается отношение времени обработки к длительности входного PCM. Контрольная сумма рассчитана на сравнение одной платформы и версии рантайма.

Параметр `LavPulseSourceRoot` задаёт абсолютный путь к проверяемому checkout. Собирайте один и тот же тестовый проект для двух версий. Чередуйте прогоны после прогрева с одинаковыми настройками CPU и JIT. Чтение PCM измеряется с прогретым файловым кэшем, а ZIP формируется в памяти. Задержки визуализации, пропуски на системном аудиовыходе и энергопотребление измеряются на целевом устройстве отдельно.

Дополнительные сценарии измеряют FFT четырёх размеров, диагностическое декодирование готовых огибающих, ядро кроссфейда, смесь двух или четырёх PCM-источников и очередь с частой перемоткой. CSV содержит максимальную длительность блока. Контрольная сумма аудио охватывает 4096 блоков отдельного воспроизводимого прогона вне замера.

## Playback under load

```sh
dotnet run --project tools/benchmark -c Release -- stress 360000 2 1
dotnet run --project tools/benchmark -c Release -- analysis-memory 4 audit
```

`stress` alternates tracks and seeks during synthetic playback. Its arguments give the number of blocks, concurrent ordinary analysis workers and export workers. A render overrun uses the nominal duration of a 1024-frame block. The tool reports p99.9, managed bytes on the calling thread by phase, and SHA-256 of every resulting audio block. The hash is calculated outside the timed render call. The run processes PCM as fast as it can. For example, 360,000 blocks correspond to 128 minutes of PCM without emulating 128 minutes on a device. The worker task is canceled and joined before its temporary files are deleted.

`analysis-memory` measures the peak and end-of-run resident metrics for simultaneous 120-second synthetic tracks. Use a fresh process for each measurement and compare `standard` and `audit` at 1, 2, 4 and 8 workers. RSS, live managed bytes and cumulative allocation describe different parts of memory use.

## Воспроизведение под нагрузкой

`stress` воспроизводит синтетические переходы и перемотки одновременно с анализом и экспортом. Числа после команды задают количество блоков, анализаторов и экспортов. Итог содержит p99.9, аллокации по фазам и общий SHA-256 PCM. Пересчёт длительности PCM не равен длительности работы устройства. `analysis-memory` отдельно измеряет аллокации, пиковую RSS и остаток после GC при обработке 120-секундных треков в обычном или диагностическом режиме.
