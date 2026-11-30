# Experimental playback PCM read-ahead

The default constructor continues to use the synchronous PCM reader. Build the app with `-p:LavPulseExperimentalPcmPrefetch=true` to exercise the alternative queue. Each active or prepared source has one file worker and six 1024-frame pages (24 KiB of PCM). File reads happen on that worker. It sleeps on an event and wakes when the render cursor crosses a page, seeks or requests shutdown.

The render reader leases only a published page. It copies complete requested input, including interpolation lookahead, before changing the source cursor. A seek changes the even revision through an odd transition. The worker may refill an unleased old page without a consumer draining it. Both the revision and page index are verified before copying. A seek applies at the next render boundary and does not remove samples already submitted to the device. A blocking OS read can delay the next generation. The file worker closes the file after its last I/O. The audio block never joins the worker.

If the incoming deck is still warming, a requested transition waits while the current deck can continue. An active crossfade freezes both cursor positions and the fade when a required PCM segment is missing. Silence is counted separately and never treated as source PCM. Recovery ramps the next 128 frames. EOF and corruption keep their own semantics. Under normal supply, PCM and exact fade arithmetic are preserved. Abrupt silence can be audible and should be checked on hardware.

## Экспериментальный PCM

Флаг `LavPulseExperimentalPcmPrefetch=true` подключает рабочую очередь к фоновому читателю. Старый режим используется по умолчанию. На источник выделяется 24 КиБ PCM. Вместо опроса каждые 4 мс воркер просыпается по событию. Неиспользуемая страница старого поколения может быть перезаписана без потребителя. Слот после публикации доступен только через аренду. Перемотка применяется на границе блока. Единственная начатая файловая операция всё ещё может задержать подготовку новой позиции.

При нехватке PCM активный кроссфейд удерживает обе позиции и фазу. Неизрасходованная часть заполняется тишиной и считается отдельно. Через 128 кадров восстановление достигает обычной громкости. Ошибка накопителя и EOF отличаются от нехватки. Позиция после перемотки относится к программному аудиотракту. Задержка до слышимого изменения, щелчки и энергопотребление требуют измерения на устройстве.

## Progress after a seek

A reader can briefly lease an old-generation ready page before finding the tag mismatch. If the worker skips that slot, releasing the stale lease signals the worker. A normal matching read retains the existing page-boundary wake policy. A faulted worker reports an I/O error on a missing read, including when the worker stopped unexpectedly outside a normal per-generation read error.

The deterministic regression pauses the old worker and the stale reader, then observes the worker reading the next slot. It requires the first requested page to load after the lease is released, without another read or cursor advance.

## Продвижение после перемотки

Читатель может ненадолго арендовать готовую страницу старого поколения до проверки её метки. Если работник пропустил слот, освобождение аренды после несовпадения будит работника. Для успешного чтения сигнал по-прежнему отправляется на границе страницы. Аварийное завершение работника обнаруживается как ошибка I/O при отсутствии запрошенных данных.

Регрессия управляет моментом старого чтения и освобождения аренды. Запрошенная страница должна заполняться без второго запроса и без продвижения курсора.

## Synchronous PCM window / Синхронный PCM-буфер

The default synchronous reader now allocates its 32 KiB window when a voice is prepared. A FileStream with managed buffering disabled refills that window on demand. Opening the voice does not pre-read audio. Short reads and EOF still fail if a requested range cannot be returned. The window is owned by the active reader and the background-prefetch mode keeps its independent bounded pages.

In the stock stress benchmark with forced transitions and seeks (16,384 blocks per run, A/B/B/A) allocation inside the render callback moved from 520.001 to 5.625 bytes per block, and control-side allocation went from 93.408 to 605.033 bytes per block. The output SHA-256 was identical. The regression reproduces a 32,960 byte first incoming block on the original code and enforces that the eager window does not appear on the render thread. The I/O remains synchronous in this mode.

Синхронная дека выделяет окно 32 КиБ при подготовке. Чтение в него остаётся по первому запросу, поэтому открытие источника не делает дополнительного ввода-вывода. Основная часть аллокаций перешла на управляющий поток. Фоновый режим сохраняет собственные страницы.
