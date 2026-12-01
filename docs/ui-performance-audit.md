# UI responsiveness / Отзывчивость интерфейса

The player, artwork cards and overlay motion share the existing display clock. Spectrum refreshes preserve the active callback. The deck and overview transitions release their layout at the end of the move. Empty decks and unchanged whole-BPM labels avoid repeated property writes. Track sizes, saved grids and queue serialization are handled off the UI thread after capturing the current generation or membership.

LavPulse uses Inter and separate roles for track names, list titles, artists, headings, actions and numeric information. Long titles keep their full accessible description, descriptive text wraps, and numbers with units stay together. The main artist caption can use two lines and retains its links. Fixed-height queue rows still require a device check at unusually large system text scales.

Detailed performance export includes callback interval and managed update distributions. It records count, mean, P50, P95, P99, P99.9, maximum and counts over four frame budgets. A 0.25 ms histogram approximates percentiles. Values in its overflow bucket may resolve to the maximum. Notifications, system presentation, and GPU time require separate traces. See the [runtime diagnostics procedure](../tools/runtime-diagnostics/README.md).

- [Player transitions](ui-player-transitions.md)
- [In-window overlays and input](ui-overlays.md)

## Русская версия

Плеер, обложки и оверлеи используют общий кадровый цикл. Переход деки и обзорной волны освобождает место для остальных элементов на границе анимации. Сохранение очереди работает с зафиксированным составом медиатеки. Построение хранимых объектов выполняется в фоне.

Роли текста сохраняют Inter, иерархию и системное масштабирование. Описания переносятся по словам, названия треков ограничены доступной шириной, а числовые величины держатся рядом с единицами. Две строки имени исполнителя сохраняют ссылки. При увеличенном системном тексте проверьте высоту виртуализированных строк и расположение кнопок на телефоне.

Расширенная диагностика показывает интервалы кадрового источника и время управляемого обновления. Фактическое отображение, GPU и системные пропуски следует измерять по FrameTimeline в одинаковых условиях до и после. [Процедура измерений](../tools/runtime-diagnostics/README.md)
