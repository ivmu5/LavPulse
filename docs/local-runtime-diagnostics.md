# Local performance diagnostics

Open Settings, Reports, Performance. Start a fresh session, optionally choosing detailed counters. Reproduce the issue, mark it, and stop collection. The JSON button copies the system report to the clipboard. The report contains no automatically added track names, paths or device identifiers. Marker comments are included if typed.

The managed render histogram uses 257 fixed counters and 0.25 ms bucket bounds. Values beyond 64 ms use the overflow bucket and the reported maximum. The budget is computed from the requested frames at 48 kHz. Detailed mode adds display callbacks, accepted updates, spectrum invalidation counts, GC counts and five-second memory samples. The clock starts when the session is started. These are local render and application metrics. Use the Android Perfetto tools for Draw, system presentation and AudioTrack underruns.

## Локальная диагностика

Откройте «Настройки → Отчёты → Производительность». Начните новую сессию, воспроизведите проблему и отметьте её. После завершения скопируйте системный JSON. Расширенный режим включает обновления интерфейса, вызовы Invalidate мастер-спектра и выборки памяти. Длительная сессия сохраняет до 64 последних ручных отметок. В приложении нет фоновой отправки отчёта.

Управляемый рендер измеряется отдельно от системного аудиовыхода. Верхняя граница шага гистограммы — 0,25 мс до 64 мс. Для хвоста выше 64 мс используется общий максимум. Для отдельных Draw, системных кадров и underrun доступны метки Perfetto из предыдущего цикла.
