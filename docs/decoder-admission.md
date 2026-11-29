# Decoder admission during playback

Track preparation and background scans previously waited on the same broadcast signal. A released decoder slot could go to a later scan while an earlier preparation was still waiting. The dispatcher now grants permits under the existing monitor, with FIFO order within preparation and scan classes. If both classes can start, up to three preparations may pass the next scan before it is granted a permit. Waiting requests have cancellable list entries. Admission and cancellation remove the same entry under the monitor, so each request has one outcome. A queued preparation also suppresses acquisition of an optional key-analysis helper.

Decoder and scan capacities continue to use the user's selected limit. Lowering the limit constrains future admissions while active operations finish. The decoder monitor belongs to background and control work. The render path has no dependency on it. The deterministic regression fills the pool, queues both classes and checks every grant without relying on thread scheduling.

## Порядок запуска декодирования

Подготовка треков и анализ раньше просыпались по одному общему сигналу. Когда освобождалось место, более поздний анализ мог обойти ожидающую подготовку. Теперь место резервируется под тем же монитором. В каждом классе действует FIFO. Если обе операции могут начаться, перед следующим анализом может пройти до трёх подготовок. Разрешение и отмена удаляют одну запись под монитором. Пока подготовка ждёт, новый вспомогательный анализ тональности не запускается.

Выбранный пользователем параллелизм задаёт пределы, а уменьшение предела влияет на следующие запуски. Тест заполняет пул и проверяет порядок выдачи мест обоим классам. Администратор слотов используется фоновыми и управляющими задачами.
