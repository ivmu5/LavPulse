# Crossfade publication

The render owner advances the fade and both PCM cursors. Controls continue to publish immutable transport state. During an active fade the render owner records both cursor positions into an inactive slot, then publishes that slot. Readers validate the slot stamp around both reads. A control edit still marks its predecessor for replacement so an in-flight edit cannot publish an older state after a conflicting render.

The Release regression measured 3,328 bytes over 32 warm blocks in the previous code, 104 bytes per block. Steady blocks allocate zero bytes after the change. Transition entry, promotion and control edits have separate lifetimes. The regression also observes both decks concurrently, edits the duration for future transitions and checks the active transition cursor.

## Публикация кроссфейда

Прогресс перехода и PCM-курсоры принадлежат владельцу рендера. Управляющие операции продолжают публиковать неизменяемое состояние транспорта. При активном переходе обе позиции записываются в неактивный слот и публикуются вместе. Читатель проверяет номер записи до и после чтения пары, поэтому возможное повторное использование слота не смешивает позиции разных блоков.

На прогретых блоках Release-тест показал 3 328 Б за 32 блока в прежнем варианте и 0 Б после изменения. Начало и завершение перехода и управляющие операции измеряются отдельно. Параллельная проверка проверяет согласованность позиций и отсутствие сброса текущего перехода при изменении настройки для следующих переходов.
