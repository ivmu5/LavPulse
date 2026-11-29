# Queue position publication

The render owner publishes the final source-frame position through an atomic scalar during steady single-deck playback. A structural transition still publishes a new object. The returned snapshot is a value and keeps its own position. The queue can also reposition its private PCM cursor without allocating a standalone seek request.

A control edit marks the publication before it reads cursor positions for its replacement. The renderer commits the scalar before checking that mark. If the mark wins, the renderer publishes a fresh reference and the edit retries against the new state. If the renderer misses the mark, its cursor update preceded the control snapshot. A reused reference always represents the same control state and voice ownership. Incoming deck positions are captured together with outgoing positions during a crossfade.

The Release check asserts zero allocations in a warmed steady loop, including repeat wraps. Transport regressions cover competing edits, pause, resume and deck transitions. Use the `queue` benchmark to compare allocation, latency and whole-stream hashes.

On Linux x64 the steady queue read and in-memory master render went from 168 B/block to 0 B/block. Explicit control edits and structural changes can allocate. File reads and the monitor in presentation history still affect latency. The runtime trace also contains a 32 KiB file buffer allocated on its first read, which can fall within a transition.

## Публикация позиции очереди

После штатного блока с одной декой поток рендера атомарно публикует очередную позицию. При переходе между деками создаётся новая публикация. Полученный снимок содержит собственную копию позиции. Переход на новый кадр внутри очереди использует курсор, принадлежащий потоку рендера.

Команда управления помечает публикацию до чтения курсоров для снимка. Поток рендера записывает позицию до проверки метки. Если команда успела поставить метку, рендер публикует новую ссылку и команда повторяет попытку. Если рендер не увидел метку, его запись позиции предшествует снимку команды. Позиции обеих дек при смешивании по-прежнему хранятся в одной публикации.

Регрессионная проверка требует нулевых выделений в прогретом цикле, включая повторы. Бенчмарк `queue` измеряет задержки, аллокации и контрольную сумму аудиопотока. На Linux x64 штатное чтение очереди и рендер мастера снизились со 168 Б до 0 Б на блок. Новые команды и переходы продолжают выделять память. Синхронное чтение файла и монитор истории требуют отдельной проверки задержек.
