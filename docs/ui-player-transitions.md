# Player transitions / Переходы плеера

The deck views stay attached to two fixed grid slots. Exit and overview effects update clipping, translation and opacity on the existing display clock. Geometry is committed at the end of the collapse. In a capped viewport the final layout can move the surviving deck when the outgoing slot is released. During handoff the queue keeps its viewport until that boundary.

Refreshing the display resets its deadline without recreating an active native callback. Unloading the spectrum view stops the display loop and loading it reconciles the requested subscriptions. Android avoids writing an unchanged display-rate request.

A prepared next track can populate the hidden artwork card before the mix. It cannot replace an outgoing card. File metadata and cache size reads begin on a background worker. Both size labels use the same media length. A deck requests saved manual markers after it binds a track. A result for a different track is ignored by each deck.

The portable suite checks the display cadence, track storage, beat grid and playback transitions. Use the Android runtime diagnostics to measure presentation on a device with fixed refresh rate and repeated manual and automatic transitions.

Tap a deck title to open its actions. The waveform controls tuck beneath the overview and return after it reopens. The overview keeps its layout until the animation boundary and animates opacity and scale on the display clock.

## Русская версия

Деки сохраняют нативные представления и меняют строки контейнера после завершения эффекта. Во время анимации меняются отсечение, смещение и прозрачность. Компоновка освобождает место на границе перехода. При ограниченной высоте этой границе соответствует изменение положения оставшейся деки.

Изменение частоты экрана обновляет расписание уже работающего источника кадров. После выгрузки представления источнику кадров больше не требуется подписка. Размер файлов считается в фоне. Сохранённые ручные доли считываются после назначения трека деке, включая отложенное появление второй деки.

Действия деки открываются через её заголовок. При переходе кнопки уходят под обзорную волну и выдвигаются после её восстановления. Прозрачность и масштаб обновляются общим кадровым циклом.

Use the track title to open deck actions. The waveform keeps a fixed slot while the feedback and rhythm controls move behind its surface. The action and radial overlays share one dimming layer beneath their interactive content.
