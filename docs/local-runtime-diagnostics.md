# Local performance diagnostics

Open Settings, Reports, Performance. Start a fresh session, optionally choosing detailed counters. Reproduce the issue, mark it, and stop collection. The JSON button copies the system report to the clipboard. The report contains no automatically added track names, paths or device identifiers. Marker comments are included if typed.

The managed render histogram uses 257 fixed counters and 0.25 ms bucket bounds. Values beyond 64 ms use the overflow bucket and the reported maximum. The budget is computed from the requested frames at 48 kHz. Detailed mode adds display callbacks, accepted updates, spectrum invalidation counts, GC counts and five-second memory samples. The clock starts when the session is started. These are local render and application metrics. Use the Android Perfetto tools for Draw, system presentation and AudioTrack underruns.

## Локальная диагностика

Откройте «Настройки → Отчёты → Производительность». Начните новую сессию, воспроизведите проблему и отметьте её. После завершения скопируйте системный JSON. Расширенный режим включает обновления интерфейса, вызовы Invalidate мастер-спектра и выборки памяти. Длительная сессия сохраняет до 64 последних ручных отметок. В приложении нет фоновой отправки отчёта.

Управляемый рендер измеряется отдельно от системного аудиовыхода. Верхняя граница шага гистограммы — 0,25 мс до 64 мс. Для хвоста выше 64 мс используется общий максимум. Для отдельных Draw, системных кадров и underrun доступны метки Perfetto из предыдущего цикла.

## Bounded timeline

Choose 1, 5, 15 or 60 seconds in Settings → Reports → Performance. Up to 120 recent intervals contain independent render histograms and exact interval maxima. Global timing retains the entire session. The 0.25 ms buckets give an upper bound to the in-range percentile estimate. Missing intervals mean that no render sample was available. The JSON includes a count of skipped interval writes under concurrent or out-of-order delivery.

Detailed mode samples cumulative display signals, accepted frame updates, invalidations, actual master-spectrum Draw calls and summed Draw duration. It also records PCM counters and memory and GC samples on a separate timer. Compare differences of adjacent cumulative values. Device presentation and native audio underruns require a platform trace. JSON, system share and ZIP containing performance.json are available. Files enter the share menu after a complete write and an atomic move. The current fields remain compatible with the previous JSON layout.

## Ограниченная временная шкала

Выберите 1, 5, 15 или 60 секунд в «Настройки → Отчёты → Производительность». В шкале до 120 последних интервалов с отдельными аудиогистограммами и точными максимумами. Итоговая гистограмма покрывает всю сессию. В пределах шкалы шаг 0,25 мс даёт верхнюю границу квантиля. Если в интервале нет записи, приложение не получило измеренный аудиоблок. Счётчик skippedRenderSamples показывает пропуски интервальной записи из-за конкуренции или обратного порядка.

В расширенном режиме сравнивайте разности соседних накопительных счётчиков и точное время их снимков. Draw относится к мастер-спектру, Invalidate является запросом и не означает презентацию кадра. До перехода в медиатеку и сразу после этого оставьте проблемные метки. Сопоставьте JSON с двумя одинаковыми окнами Perfetto FrameTimeline. Перед передачей устройством JSON или ZIP полностью записывается во временный файл и перемещается атомарно.
