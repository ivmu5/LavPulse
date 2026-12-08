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

A Linux headless check created and retired 40 instances each of the settings panel, library panel and feedback wheel. No weak reference to those views survived the test's collection. The library screen's encoded thumbnail cache is bounded at 96 entries and 4 MiB and clears on close. The headless cycle excludes Android view handlers and decoded graphics resources.

## R06 / SET-006 — detailed waveform

The saved envelope starts at one point per 40 ms and gets coarser on long tracks. The 1–3 s deck windows can use 5 ms peaks built on a worker from the existing PCM cache. A deck retains up to two 10 s pages of 32 KB of point data each. A new page can transiently add 32 KB while it is being built. At 1× playback speed, the PCM read rate is about 0.48 MB/s per deck plus a short filter lead-in. Seek previews use available geometry, then request a new page after release. The saved waveform is available while a page is pending or when the PCM file cannot be read.

On Linux x64 with .NET 10.0.402 and an AMD EPYC 9V74, a warm-cache run of 40 synthetic stereo PCM page reads measured 3.18 ms P50, 3.57 ms P95 and 32,224 managed bytes per 10 s page. The portable checks measured zero additional bytes for cached viewport movement at 60 and 120 FPS. Page production and mesh rebuilds are separate operations from steady-state frames.

For the R12 performance audit, compare the 15 s baseline against the updated 15 s and 1 s windows on Windows and Android at 60 and 120 FPS. Capture steady playback, page boundaries, seek and replay at either edge, range changes, and crossfade with a library scan active. Repeat with old analyses and with wired and Bluetooth outputs. Include device-route changes after R07 adds automatic compensation. Record frame intervals and misses, CPU and GPU time, managed allocations and resident memory, PCM reads and audio underruns.

## Русская версия

Плеер, обложки и оверлеи используют общий кадровый цикл. Переход деки и обзорной волны освобождает место для остальных элементов на границе анимации. Сохранение очереди работает с зафиксированным составом медиатеки. Построение хранимых объектов выполняется в фоне.

Роли текста сохраняют Inter, иерархию и системное масштабирование. Описания переносятся по словам, названия треков ограничены доступной шириной, а числовые величины держатся рядом с единицами. Две строки имени исполнителя сохраняют ссылки. При увеличенном системном тексте проверьте высоту виртуализированных строк и расположение кнопок на телефоне.

Расширенная диагностика показывает интервалы кадрового источника и время управляемого обновления. Фактическое отображение, GPU и системные пропуски следует измерять по FrameTimeline в одинаковых условиях до и после. [Процедура измерений](../tools/runtime-diagnostics/README.md)
