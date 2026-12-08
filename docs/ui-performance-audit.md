# UI responsiveness / Отзывчивость интерфейса

The player, artwork cards and overlay motion share the existing display clock. Spectrum refreshes preserve the active callback. The deck and overview transitions release their layout at the end of the move. Empty decks and unchanged whole-BPM labels avoid repeated property writes. Track sizes, saved grids and queue serialization are handled off the UI thread after capturing the current generation or membership.

LavPulse uses Inter and separate roles for track names, list titles, artists, headings, actions and numeric information. Long titles keep their full accessible description, descriptive text wraps, and numbers with units stay together. The main artist caption can use two lines and retains its links. Fixed-height queue rows still require a device check at unusually large system text scales.

Detailed performance export includes callback interval and managed update distributions. It records count, mean, P50, P95, P99, P99.9, maximum and counts over four frame budgets. A 0.25 ms histogram approximates percentiles. Values in its overflow bucket may resolve to the maximum. Notifications, system presentation, and GPU time require separate traces. See the [runtime diagnostics procedure](../tools/runtime-diagnostics/README.md).

- [Player transitions](ui-player-transitions.md)
- [In-window overlays and input](ui-overlays.md)

## R04 / AND-002 — Android memory

The Android API 36 ARM64 capture `LavPulse_Diagnostics_20261208_134246.zip` sampled the first session 21 times. Values are in MiB.

| Sample from session start | Working set | Managed bytes | GC committed | Cumulative managed allocations |
|---|---:|---:|---:|---:|
| <1 s | 272.2 | 4.4 | 0.0 | 0.0 |
| 3 min, growth event | 632.1 | 40.6 | 35.8 | 511.0 |
| 9 min 30 s, maximum working set | 697.3 | 29.8 | 24.8 | 1539.2 |
| 10 min, final sample | 588.2 | 41.9 | 34.2 | 1666.1 |

Playback started at 4 min 14 s. The early growth overlaps a library visit, metadata review and analysis. The trace contains six completed settings visits, two library visits and two equalizer visits in the first session. It also contains background/foreground changes and five completed analyses. It has no per-wheel lifetime events, native heap breakdown or GPU memory samples. Working set and GC committed bytes both fell from earlier peaks during the session. A workload-specific retained-memory trend still needs the repeatable R04 capture.

The source audit followed native view detachment, graphics invalidation, cached ring paths, overlay and gesture subscriptions, section timers, and catalog thumbnail/metadata retention. The feedback surface releases its paths and input handlers when closed. The geometry checks exercise 40 wheel cache lifetimes. To assess native view and graphics retention, use the device procedure and compare it with the WIN-003 screen lifecycle capture. [R04 device procedure](../tools/runtime-diagnostics/README.md#r04--and-002-memory-audit)

## Русская версия

Плеер, обложки и оверлеи используют общий кадровый цикл. Переход деки и обзорной волны освобождает место для остальных элементов на границе анимации. Сохранение очереди работает с зафиксированным составом медиатеки. Построение хранимых объектов выполняется в фоне.

Роли текста сохраняют Inter, иерархию и системное масштабирование. Описания переносятся по словам, названия треков ограничены доступной шириной, а числовые величины держатся рядом с единицами. Две строки имени исполнителя сохраняют ссылки. При увеличенном системном тексте проверьте высоту виртуализированных строк и расположение кнопок на телефоне.

Расширенная диагностика показывает интервалы кадрового источника и время управляемого обновления. Фактическое отображение, GPU и системные пропуски следует измерять по FrameTimeline в одинаковых условиях до и после. [Процедура измерений](../tools/runtime-diagnostics/README.md)
