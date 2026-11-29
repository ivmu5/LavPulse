# Bounded PCM prefetch experiment

`PcmPrefetch` has one I/O worker and one audio reader per stereo PCM16 source. A full slot is visible after a release store of its sequence. The reader acquires that sequence before accessing the header and payload. The writer reuses a slot only after acquiring the reader's released sequence. Control callers publish a new seek as a unique request. A read applies the last request visible at its start. A slow completion can only publish data tagged with the old request, which the reader skips. The worker owns the stream through completion and cancellation. No slot belongs to an external pool.

Each read returns the count, source position and outcome. A partial or empty read clears the unused portion. Temporary underrun, end, fault and shutdown have distinct outcomes. A starved read advances by the real source frames supplied. A consumer still has to decide how to handle envelopes and deck synchronization on recovery. The worker checks for released capacity on a four millisecond async timer when idle. Its wake-up and power cost needs profiling. One outstanding I/O can delay a new seek even though stale data cannot reach a later read. The existing player continues to use its normal source.

```sh
dotnet run --project tools/pcm-prefetch -c Release
dotnet run --project tools/pcm-prefetch -c Release -- --bench 0 4 1100 65
dotnet run --project tools/pcm-prefetch -c Release -- --bench 100 4 1100 65
```

Depths are 0 (synchronous), 20, 50, 100, 250, 500 or 1000 ms. The fixture injects a 65 ms delay into each independently phased stream about every two seconds. In one Linux x64 run at 100 ms depth and four sources, 0 of 1100 blocks exceeded the nominal budget and the full PCM hash matched the synchronous case. The synchronous run exceeded the budget on 46 blocks. These are synthetic, wall-clock paced block reads. The ring adds 19,200 bytes of PCM per deck at 100 ms. Device buffering is independent of that depth.

## Эксперимент с ограниченной предзагрузкой PCM

У каждой деки собственное кольцо PCM16 и один фоновый читатель. Поток рендера видит слот после записи счётчика публикации, а повторное использование слота возможно после окончания копирования. Каждая перемотка публикует отдельный запрос. Рендер применяет последний запрос, видимый в начале блока, и пропускает старые слоты. Источник освобождается после завершения рабочего потока. Рендер не ждёт ввода-вывода.

Чтение возвращает кадры, позицию и статус. Нехватка данных учитывается отдельно от конца трека и ошибки. Неиспользованная область заполняется нулями. Для непрерывного подключения к плееру требуется политика восстановления кроссфейда, а также тесты устройств. Пока своя операция чтения не завершилась, новый запрос может ждать подготовки, даже если предыдущие данные отбрасываются. При 100 мс на деку выделяется 19 200 байт для PCM. Эта глубина не меняет размер очереди аудиодрайвера.
