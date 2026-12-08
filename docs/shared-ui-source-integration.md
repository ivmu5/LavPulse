# Using the shared UI

Normal builds pin all Laveyana.Maui.UI packages to 1.26.12.6 on all supported targets. The core, Windows and Android package versions are pinned together in [SharedUi.props](../SharedUi.props), imported by MauiPlatforms.props and the portable regression checks. No local library checkout is required.

The shared path includes notifications, HSV picker, display clock, Android frame callback, adaptive layout, list/tree geometry, swipe math, popup placement, marquee and contrast. The adapters retain LavPulse's theme, musical models, gestures and window insets.

To develop against an unreleased library checkout, pass an absolute path:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
```

The temporary compatibility path can still be selected explicitly with `-p:UseSharedLaveyanaUi=false`. Remove it only after native visual and lifecycle parity has been verified. Playback and DSP projects remain independent of MAUI.

## Совместная проверка

Штатная сборка и переносимые регрессионные проверки закреплены на версии 1.26.12.6. Общая версия закреплена в SharedUi.props. Для разработки неопубликованных API можно указать абсолютный путь LaveyanaMauiUiSource. Новые общие компоненты включены по умолчанию; временный резервный путь доступен через UseSharedLaveyanaUi=false до проверки на устройствах. Музыкальные модели, DSP и транспорт остаются в LavPulse.

## Five-zone workspace and split notification flow

The coordinated V1 package pin enables the five-zone workspace geometry and split notification flow by default. For regression comparison, set `-p:EnableFiveZoneWorkspace=false`. For an explicit source build:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI -p:EnableFiveZoneWorkspace=true
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI -p:EnableFiveZoneWorkspace=true
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI -p:EnableFiveZoneWorkspace=true
```

The five-zone source workflow checks the released library's source revision separately from ordinary NuGet package builds. Keep this comparison during the staged V1 migration. The existing LavPulse layout remains in control; migration to the library-owned workspace, navigation and background jobs is a separate step. Verify real-device overlay motion, resizing during animation, background completion, dismissal and focus/scroll preservation before treating the visual implementation as complete.

## V1 application and window ownership (M02)

The application registers the library Core services once. The UI scope tree is created when the first player window opens; each window owns an independent child scope. The player's existing cancellation source links to the window token, and the window destruction handler joins player shutdown before disposing its scope. Closing the last window releases the application scope. A later window creates a fresh tree. Concurrent close callers observe the same page shutdown task. This step does not relocate audio services, change file formats or replace the player layout. The workspace migration will transfer window scope ownership to the shared workspace rather than create a second independent scope.

Portable checks cover independent window cancellation, shared root lifetime, idempotent disposal, reopening after all windows close and recovery after a child disposal failure. Native close and recreation remain device checks.

## Области приложения и окна V1 (M02)

Core регистрируется один раз. При открытии первого окна создаётся область приложения, каждое окно получает независимую дочернюю область. Токен окна связан с отменой операций плеера; при закрытии сначала завершается работа плеера, затем освобождается область окна. Последнее окно освобождает корневую область. При повторном открытии создаётся новое дерево. Повторные запросы закрытия страницы получают одну задачу завершения. Аудиодвижок, формат хранения и компоновка не меняются.

## M03a — explicit workspace host (source candidate)

The opt-in host uses the `AttachOwned` API from UI PR #64. The normal NuGet build still uses 1.26.12.1 and does not enable this host. The pinned source workflow enables it on Windows and Android:

```sh
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI -p:EnableOwnedWorkspace=true -p:RuntimeIdentifierOverride=win-x64 -p:Platform=x64
```

The existing PlayerView is a borrowed, full-viewport Content slot, not a second centered layout. This intentionally retains the current player geometry, spectrum, notifications, theme and navigation. The workspace owns the exact M02 window scope. The app closes the player first, then joins workspace shutdown, then releases the window lease/application root. Windows chrome receives the player explicitly rather than assuming it is the direct page content.

This is a compatibility bridge, not the completed five-zone slot migration. Native startup, window size, focus, scroll, caption/theme, overlays and continuous playback through resize and close need device checks. M03b must move individual sections to workspace profiles and remove redundant layout ownership before enabling the host in normal package builds.

## M03a — подключение Workspace (кандидат из исходников)

Флаг `EnableOwnedWorkspace=true` включает новый хост только при сборке с исходниками библиотеки, содержащими `AttachOwned`. Обычная сборка по NuGet остаётся неизменной. PlayerView передаётся как заимствованная полноразмерная секция Content. Геометрия, спектр, уведомления, оформление и навигация пока сохраняются внутри него. Сначала завершается плеер, затем Workspace, затем освобождается аренда области окна и корень приложения. Заголовок Windows получает PlayerView явно. Перенос пяти отдельных секций и удаление старой компоновки относятся к M03b; необходима проверка на устройствах.

## M03b1 — library-managed content frame (source candidate)

With `EnableOwnedWorkspace=true`, the application shell remains the direct MainPage content. UI PR #65 provides `AttachOwnedIn` for the one embedded workspace inside PlayerView. The library owns the content grid and applies a typed Content slot with page-specific tracks calculated from the existing geometry policy. The legacy LayoutManager is not compiled in this mode. This preserves the current background spectrum, ancestor-based control lookup, theme, input blocking, and native caption. Route changes update the profile only when the rail requirement changes; viewport changes are handled by the workspace itself. Ordinary NuGet builds still use the unchanged legacy layout. Profile commit timing is reported separately as workspace.profile, not as the old measure/arrange metric.

The portable geometry parity checks cover tiny windows, portrait, short landscape, desktop and 4K with platform insets and rail modes. Individual navigation/action sections and notifications are still retained inside the player/panels; extracting them is the next step. Native measurement, input and rendering parity require device checks.

## M03b1 — управление центральной областью библиотекой

При `EnableOwnedWorkspace=true` оболочка PlayerView остаётся содержимым MainPage. Новый `AttachOwnedIn` (UI PR #65) размещает единственный Workspace внутри неё. Библиотека применяет типизированную секцию Content и размеры Grid, рассчитанные по прежней политике. Старый LayoutManager в этом режиме не компилируется. Спектр, оформление, поиск родительского PlayerView, блокировка ввода и заголовок сохраняются. Изменения маршрута обновляют профиль при изменении потребности в боковых областях; изменения размера обрабатывает Workspace. Метрика workspace.profile учитывает применение профиля, а не прежние Measure/Arrange. Обычная NuGet-сборка остаётся неизменной. Перенос отдельных боковых секций и уведомлений предстоит выполнить отдельно.


## M03b2 — library navigation and actions

In the source-only owned workspace mode, the active library page exports its existing navigation scroll view and operation scroll view into the standard Navigation and Actions slots whenever symmetric rails fit. Both views are reparented, not cloned. On portrait/compact windows or route changes, they return to the original panel; the catalog selector and inline actions remain available. The split preserves the prior combined frame and central width. Portable checks sweep 320–3840 DIP across three viewport heights and verify rail eligibility and width conservation. The old package path, settings and queue editor layouts, and notification rails are unchanged. Native focus, active scan, input, and resize behavior still require device verification.

## M03b2 — навигация и действия медиатеки

В режиме Workspace из исходников существующие списки навигации и операций медиатеки передаются в секции Navigation и Actions, когда помещаются симметричные боковые области. Представления не дублируются. При уменьшении окна или смене страницы они возвращаются в панель; компактные действия остаются доступны. Сохраняются прежняя суммарная ширина и центральная область. Проверки перебирают ширины 320–3840 DIP при трёх высотах. Настройки, редактор очереди, уведомления и обычная NuGet-сборка пока не меняются. Нужна проверка на реальных устройствах.


## M03b3 — settings navigation and actions

The same workspace rail hosts now serve the active settings panel. Wide layouts reuse the existing section navigation ScrollView and Reset button in Navigation and Actions. Save/Cancel remain in the central footer. Compact layouts return both views to their original containers and use the existing one/two-column policy. Pending numeric edits are committed before native reparenting; the active section view and draft settings are retained, not rebuilt. The geometry policy and its existing portable sweep are shared with the library page. Route switches clear the prior owner's controls before assigning the next owner. The normal NuGet build remains unchanged. Native scroll retention, keyboard focus and pending input across resizing still require device verification.

## M03b3 — боковые секции настроек

Секции Navigation и Actions используются и на странице настроек. При достаточной ширине в них переносятся существующие ScrollView разделов и кнопка сброса. Сохранение и отмена остаются в центральной области. В компактном режиме контролы возвращаются в исходные контейнеры. Числовые поля фиксируются до переподключения; активный редактор и черновик настроек не пересоздаются. Общая геометрия проверяется существующим набором переносимых тестов. Реальное сохранение фокуса и прокрутки требует проверки на устройствах. NuGet-сборка пока неизменна.


## M03b4 — queue editor actions

The active queue editor uses the same standard workspace rails when the symmetric layout fits. Actions borrows its existing side-action stack (Clear queue and Done in short landscape, as before). Navigation intentionally reserves empty space because the queue editor has no navigation menu. The list, rows, selection set, query, editor and playback state are not reparented or recreated. The internal rail widths are zero while workspace rails are active; portrait and compact layouts return the original stack to the editor grid. Geometry changes cancel native drag without committing a pending drop and close revealed swipe actions on rail transitions. The previous inline behavior remains the default NuGet path. A portable policy check exercises 24 combinations of viewport layout, editing, short landscape and external ownership. Real-device drag, scroll, focus and continuous playback still require validation.

## M03b4 — редактор очереди

При достаточной ширине активный редактор использует существующую секцию Actions для блока действий. Navigation остаётся симметричным резервом: отдельной навигации редактора нет. Список, строки, выделение и поисковый запрос не пересоздаются. Внутренние боковые колонки обнуляются, а при уменьшении окна блок возвращается в прежний Grid. При смене геометрии незавершённое перетаскивание отменяется без применения перемещения. При смене владельца секции закрываются раскрытые свайпы. Добавлена проверка 24 комбинаций режима редактирования, размеров, ориентации и владения секциями. Нативное поведение требует проверки; обычная NuGet-сборка не меняется.


## M03c — notification ownership

In source-only owned workspace mode, the existing notification host is created once in PlayerView so that settings and any startup messages are available before window attachment. UI PR #66 adds AdoptNotifications, transferring that exact instance to the workspace after its initial profile commits. The host retains its original visual surface, card/operation identities, styles, corners, timeout settings and existing shared display frame callback. The workspace now applies the compact operation rail inset on layout commits and disposes the host during teardown. The old independent SizeChanged inset handler is excluded in this mode. If attachment fails before transfer, app shutdown disposes the untransferred host. The leading exit remains a transient flight animation, and the trailing operation rail retains its overlay implementation; these are not newly allocated Grid slot views. The normal NuGet build remains unchanged. Native notification motion, input layering and startup/close are still device checks.

## M03c — владение уведомлениями

В режиме Workspace из исходников существующий UiNotificationHost создаётся один раз до применения начальных настроек. UI PR #66 добавляет AdoptNotifications: после начального профиля Workspace принимает именно этот экземпляр, сохраняя поверхность, карточки, оформление, углы, таймауты и кадровый цикл. Workspace обновляет отступ компактной области при изменении профиля и освобождает хост при завершении. Прежняя независимая подписка на SizeChanged исключена. Если запуск прерван до передачи владения, хост освобождает приложение. Левый выход остаётся анимацией, правая область — оверлеем фоновых операций; отдельные Grid-представления для них не создаются. Обычная NuGet-сборка не меняется. Нативное поведение требует проверки.


## M03d1 — single-pass workspace geometry

The owned five-zone path now calculates one value-type geometry snapshot per profile resolution: frame tracks, split contextual rails and compact notification inset. All three are derived from the same UiWorkspaceLayout result; the former three separate zone measurements and the redundant owned-host inset wrapper are removed. The legacy package build retains its original layout for comparison until a compatible UI package is published and native acceptance is complete. This changes neither breakpoints nor the visual policy. Portable checks compare 432 combinations of sizes, insets and rail modes against the independent helpers, cover four invalid viewports, and require zero managed allocations across 100,000 profile geometry calculations. This is a geometry-only test, not a measurement of native layout/rendering cost.

## M03d1 — единый расчёт геометрии

Новый пятизонный режим вычисляет единый снимок геометрии для Grid, боковых секций и отступа компактных уведомлений из одного UiWorkspaceLayout. Удалены повторные измерения зон и лишний метод отступа нового хоста. Прежняя компоновка остаётся для сравнения до публикации совместимого пакета и проверки устройств. Пороги и политика размещения не меняются. Переносимые тесты сравнивают 432 комбинации, четыре некорректных размера и требуют нулевых управляемых аллокаций на 100 000 расчётов. Это не измерение нативного рендеринга.


## M03d2 — package acceptance before default activation

The proposed first compatible package is 1.26.12.2 (not published by this PR). The committed pin remains 1.26.12.1 and the new workspace remains opt-in. The dependency guard accepts an explicit compatible source checkout or a stable package version at least 1.26.12.2 with shared UI enabled. A portable MSBuild check exercises accepted and rejected modes. The source workflow now includes the same Apple workload and iOS simulator startup smoke as the regular build, with the owned workspace enabled.

After the library publishes all three compatible packages, run **Build and release** manually with `publish_release=false`, `owned_workspace=true`, and `candidate_ui_version=1.26.12.2`. This produces normal Windows/Android/iOS/Mac Catalyst acceptance artifacts without publishing a LavPulse release. The workflow rejects acceptance overrides when publishing a release. For local builds:

```sh
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:RuntimeIdentifierOverride=win-x64 -p:Platform=x64 -p:EnableOwnedWorkspace=true -p:LaveyanaMauiUiVersion=1.26.12.2
```

Compare against the existing default artifacts: startup/close and reopening, viewport/orientation transitions, navigation and editor drafts, queue drag and scroll, notification progress/compaction, overlay input/focus, spectrum and uninterrupted playback. Only after package and native acceptance should a separate PR change the default pin and mode, then remove the legacy manager. If the eventual compatible library version differs, adjust the minimum and test matrix before activation.

## M03d2 — проверка пакета перед активацией

Предлагаемая первая совместимая версия — 1.26.12.2 (этот PR её не публикует). Текущий pin 1.26.12.1 и старый режим по умолчанию сохраняются. Проверка MSBuild разрешает новый Workspace при подключении совместимых исходников или стабильного пакета не ниже 1.26.12.2. Добавлены проверки допустимых и недопустимых режимов и Apple-сборки из исходников, включая запуск iOS Simulator.

После публикации трёх совместимых пакетов запустите Build and release с `publish_release=false`, `owned_workspace=true`, `candidate_ui_version=1.26.12.2`. Полученные артефакты предназначены для проверки без выпуска LavPulse. Workflow отклоняет параметры проверки при запросе публикации. Сравните запуск, закрытие и повторное открытие, ориентацию, черновики, прокрутку и перетаскивание, уведомления, ввод, спектр и непрерывность воспроизведения со старой сборкой. Отдельный PR изменит pin и режим по умолчанию только после проверки пакетов и устройств; удаление старого LayoutManager последует после этого. Если фактическая версия пакета отличается, необходимо согласовать минимальную версию и тесты.


## M03d3 — audited package acceptance (current)

The package pin is now 1.26.12.3, which incorporates the six stabilization fixes recorded in the library audit. All three packages use the same exact version. The source checkout is pinned to the corresponding library master commit `fc119f032ca0daf7b9870c71f9b0fc8ee5bacb50`. Earlier sections document their historical migration steps, not the current dependency pin. The default Workspace remains the legacy implementation until device acceptance.

The Five-zone source integration workflow exercises the owned Workspace against both dependency modes on portable, Windows, Android, iOS simulator and Mac Catalyst targets. In package mode there is no library checkout; package restore/build is the acceptance gate. Windows and Android package jobs also publish downloadable **CI artifacts**, not GitHub releases: a self-contained Windows ZIP and a debug-signed APK. The ordinary Build and release PR workflow checks the existing fallback with the same package version. To try the package path locally use `-p:EnableOwnedWorkspace=true`; to compare, omit it or use `-p:EnableOwnedWorkspace=false`. Do not replace an installed release-signed APK with a debug-signed APK without planning for signature mismatch and preserving user data. Verify the device scenarios from M03d2 before enabling the new mode by default. CI compilation and simulator launch do not establish native UI parity.

## M03d3 — проверка пакетов после аудита (актуально)

Общая версия трёх пакетов закреплена на 1.26.12.3, включающей шесть исправлений аудита. Исходники CI закреплены на соответствующем SHA библиотеки. Предыдущие разделы отражают историю миграции, а не текущую версию зависимости. Старый Workspace пока остаётся режимом по умолчанию до проверки устройств.

Five-zone source integration проверяет новый Workspace в двух режимах зависимостей на переносимой платформе, Windows, Android, iOS Simulator и Mac Catalyst. В режиме пакетов исходники библиотеки не загружаются; обязательна успешная сборка с NuGet. Windows и Android дополнительно формируют артефакты CI (самодостаточный ZIP и APK с отладочной подписью) без выпуска релиза LavPulse. Обычный Build and release проверяет резервную реализацию с теми же пакетами. Для локального сравнения используйте `-p:EnableOwnedWorkspace=true` или `false`. Не заменяйте установленный APK с релизной подписью отладочным без учёта несовместимости подписей и сохранения данных. До активации по умолчанию проверьте сценарии M03d2 на устройствах.


## M03d4 — default owned Workspace (current)

The standard NuGet build with the compatible package pin now enables the library-owned Workspace, including its embedded content, contextual rails and adopted notification host. Explicit `EnableOwnedWorkspace=false` remains a temporary diagnostic comparison. Default evaluation also respects the shared-UI and five-zone opt-outs and older package overrides. Twelve MSBuild cases verify validation, default selection and the actual compiler symbol. Ordinary Build and release builds now exercise the new default from NuGet and produce normal artifacts; the source integration matrix compares pinned source (owned) and NuGet (explicit legacy). The manual non-release build accepts either `owned_workspace` or `legacy_workspace`, never both; release mode follows the repository defaults. Device verification is deferred until the end of the migration at the application owner's request. Do not treat it as already passed.

## M03d4 — Workspace по умолчанию (актуально)

Штатная NuGet-сборка теперь включает Workspace библиотеки: встроенную центральную область, контекстные секции и принятый хост уведомлений. Временный диагностический режим `EnableOwnedWorkspace=false` сохраняется для сравнения. Выбор по умолчанию учитывает отключение общей библиотеки, пятизонного режима и старую версию зависимости. Двенадцать случаев MSBuild проверяют допустимость, выбор режима и символ компиляции. Обычный Build and release проверяет новый режим из NuGet; отдельная матрица сравнивает новый режим из исходников и старый из NuGet. Для ручной проверочной сборки доступны взаимоисключающие параметры owned_workspace и legacy_workspace. Релиз использует штатную конфигурацию. Проверка на устройствах перенесена на завершение миграции по решению владельца приложения; она не считается пройденной.


## M04a — shared input bridge

One window-owned PlayerNavigationInput uses UiInputRouter to route Back in overlay, focus, child-screen, then panel order, and Forward independently. The current player still owns screen creation, draft guards and history; the bridge does not add a competing navigation history. Native MAUI Back receives the handled result synchronously on the UI thread, with no blocking join. An unexpected deferred route is observed and consumed rather than falling through to platform navigation; a nested native request is consumed while the first is running. The window lifetime cancels requests and the registrations are released during teardown. The explicit legacy build retains its previous route. Portable tests exercise layer priority, exhausted Back, independent Forward, cancellation, disposal and failure. Native keyboard/mouse binding details and managed navigation history will be migrated separately.

## M04a — общий маршрутизатор ввода

PlayerNavigationInput создаёт один UiInputRouter на окно. Back сначала закрывает оверлей, затем фокус, дочерний экран и основную панель; Forward идёт отдельным маршрутом. Создание экранов, черновики и история пока остаются у плеера, дублирующая история не создаётся. Нативный Back получает синхронный результат на UI-потоке без блокирующего ожидания. При неожиданном асинхронном результате событие поглощается до завершения, вложенная команда также не запускает второй переход. Запросы отменяются при завершении окна, регистрации освобождаются. Переносимые тесты проверяют приоритеты, исчерпанную историю, Forward, отмену, освобождение и ошибку обработчика. История библиотеки и платформенные привязки — следующие этапы.


## M04b — native input adapter bridge

The owned Android window attaches the library UiAndroidInputAdapter to the same per-window input router. AndroidX handles committed predictive Back, hardware keyboard and auxiliary mouse events, and IME dismissal. Preview progress does not change screen state. Unhandled system Back is passed to the platform; MainPage skips the duplicate player route when AndroidX falls through. Hardware presses are cancelled on focus loss and pause; the adapter is detached on window destruction and activity destruction. The legacy build retains its old callback. On Windows the existing native subclass still preserves the unhandled Escape path for fullscreen, but requests now carry actual mouse/keyboard source and gesture metadata. Do not attach both Windows adapters simultaneously. Back holds are disabled in the shared configuration until Home is implemented; the existing behavior is preserved. Device testing of IME, predictive gestures, side buttons and fullscreen Escape remains required.

## M04b — платформенный ввод

Android подключает UiAndroidInputAdapter библиотеки к единому маршрутизатору окна. AndroidX обрабатывает завершённый Predictive Back, аппаратные клавиши, боковые кнопки мыши и скрытие IME. Прогресс жеста не меняет экран. Необработанный Back передаётся платформе, а MainPage не запускает повторный маршрут при таком возврате. Потеря фокуса и пауза отменяют ожидающие нажатия; адаптер отсоединяется при закрытии окна или Activity. Windows пока сохраняет прежний обработчик для корректного выхода из полноэкранного режима по Escape, но команды получают правильные источник и жест. Не подключаем два Windows-адаптера одновременно. Удержание Back отключено до реализации Home. Проверка реальных жестов, клавиатуры и полноэкранного режима отложена до завершения миграции.


## M04c1 — typed forward routes and acknowledged replay

Replace the delegate stack with one bounded (50 entries) owner-thread history of explicit PlayerRoute values for library, settings, equalizer, queue editor, palette editor and import folder. The import route carries the existing folder provider, not a closed panel or callback. Reopening reserves an entry; success consumes it, failure leaves it for retry, and another screen closing or opening invalidates a stale completion. Import folder replay now awaits the actual read/presentation operation instead of removing the entry when asynchronous work is merely admitted. Clear history during shutdown and ignore late events from no-longer-active panels. Direct native adapter routes also check the window's stopping token. This is the preparation step for transferring history to UiNavigationScope: the current screen lifecycle, nested information stack and draft handling remain unchanged; no competing library history has been added. Tests exercise reservation, retry, stale completion, ordering, capacity, shutdown and cancellation. The native import presentation still needs device acceptance.

## M04c1 — типизированные маршруты Forward

Стек делегатов заменён одной ограниченной историей из 50 типизированных маршрутов: медиатека, настройки, эквалайзер, редактор очереди, редактор палитры и папка импорта. Маршрут папки хранит существующий источник данных, а не закрытую панель. Запись резервируется до результата: успех удаляет её, ошибка позволяет повторить попытку, новый переход делает устаревшее завершение недействительным. Повторное открытие папки теперь ожидает реального чтения и отображения. История очищается при закрытии окна; поздние события уже закрытых панелей игнорируются. Прямой вызов маршрутизатора нативным адаптером также учитывает токен завершения окна. Это подготовительный этап перед передачей истории UiNavigationScope; существующие жизненные циклы экранов, черновики и вложенные информационные страницы пока не меняются, второй стек не создаётся.


## M04c2 — shared command coordinator

The owned Workspace now takes ownership of UiNavigationService with the exact same IUiDispatcher and UiInputRouter as the application bridge and native adapters. The service serializes direct native and application Back/Forward commands with bounded admission (64). The root scope is intentionally empty in this bridge phase; absolute page presentation is rejected until the reversible player presenter exists. There is still only one live forward history, PlayerForwardHistory. Forward now awaits asynchronous import replay within the coordinator before a queued relative command can execute; cancellation is modeled rather than starting an independent native fallback. The legacy synchronous build still observes admitted asynchronous operations. Application shutdown joins navigation before releasing independent playback/library resources; Workspace shutdown joins the same idempotent service. Portable checks cover idle synchronous Back including exhaustion, native routing, cancellation and ordering of a deferred Forward followed by Back. Primary panel presentation and child-scope history remain the next migration step.

## M04c2 — общий координатор команд

Workspace принимает во владение UiNavigationService с теми же экземплярами IUiDispatcher и UiInputRouter, что используют мост приложения и нативные адаптеры. Координатор последовательно исполняет команды Back/Forward; ёмкость очереди — 64. На переходном этапе корневая область намеренно не содержит истории и отклоняет абсолютные переходы до реализации обратимого presenter. Единственной действующей историей Forward остаётся PlayerForwardHistory. Асинхронное повторное открытие папки теперь ожидается внутри команды, поэтому следующий Back не обгоняет незавершённый Forward. При закрытии приложения завершение навигации ожидается до освобождения аудио и медиатеки; Workspace повторно присоединяется к тому же идемпотентному завершению. Переносимые тесты проверяют синхронный Back, исчерпание маршрутов, отмену и последовательность асинхронных команд. Перенос визуальных страниц и дочерних историй остаётся следующим этапом.


## M04c3a — reversible primary panel lifecycle

The primary settings and library panels are fully configured before attachment; library initialization starts after successful presentation. The shared primary panel activation retains the previous view through application, restores the exact instance on failure/cancellation, and releases a discarded candidate or retired previous panel only after the outcome is known. Queue editor closure and forward-history updates are commit-side effects. Closing a library panel no longer cancels its session before visual removal; equalizer save remains a precondition for close. Appearance drafts and playback rendering availability are restored by the same presentation method. Failed apply and failed rollback are reported together; uncertain ownership is not disposed. Portable cases exercise apply, abandon, commit, rollback, cancellation and rollback failure. This is the live lifecycle foundation for the forthcoming library IUiNavigationPresenter; the coordinator root remains empty and existing history still owns the screen routes. Real MAUI reattachment and focus/scroll parity require device checks.

## M04c3a — обратимый жизненный цикл основных панелей

Медиатека и настройки полностью конфигурируются до подключения, чтение медиатеки начинается после успешного отображения. Общая активация удерживает прежнее представление до результата, восстанавливает тот же экземпляр при ошибке/отмене и освобождает только отброшенную либо заменённую панель. Закрытие редактора очереди и изменение истории выполняются после успеха. Сессия медиатеки не отменяется до визуального удаления; сохранение эквалайзера остаётся условием закрытия. Черновик оформления и доступность визуализации восстанавливаются общим методом. Ошибки применения и восстановления сохраняются вместе; при неопределённом владельце представление не освобождается. Переносимые тесты проверяют применение, отказ от подготовки, успешное завершение, откат, отмену и ошибку восстановления. Это действующий фундамент будущего IUiNavigationPresenter, а не уже перенесённая история библиотеки. Нативное повторное присоединение, фокус и прокрутка требуют проверки.


## M04c3b — managed primary presenter

The default owned workspace now starts a real UiNavigationScope at the persistent player Home and retains a two-entry primary history (Home and the selected primary panel). Settings, library and equalizer buttons submit typed addresses through UiNavigationService; primary Back/Forward use the library history, not PlayerForwardHistory. The presenter dispatches preparation, reversible apply, rollback and post-commit release to the window owner. Equalizer edits are saved before leaving; the previous instance survives until commit. The remaining typed history is only for queue/palette/import child routes; it is offered before root history only when its parent is active. Opening a new primary panel clears that child forward branch. A queue/editor action at Home suppresses a stale primary Forward until a new primary navigation. Information screens and their draft guards are still application-owned. This is intentionally a bounded migration, not full child navigation. Legacy workspace comparison retains its original primary routing. Physical device verification is deferred.

## M04c3b — библиотечный Presenter основных панелей

Штатный Workspace запускает UiNavigationScope с постоянным плеером Home и историей из двух записей (Home и основная панель). Медиатека, настройки и эквалайзер открываются типизированными командами UiNavigationService; Back/Forward этих панелей управляются библиотекой, а не PlayerForwardHistory. Подготовка, обратимое отображение, восстановление и освобождение выполняются на диспетчере окна. Перед уходом сохраняется эквалайзер; прежний экземпляр сохраняется до коммита. Оставшаяся локальная история применяется только к очереди, палитре и папкам импорта и предлагается раньше корневой истории при активном родителе. Новая основная панель очищает дочернюю ветку Forward. Действие редактора очереди на Home блокирует устаревший основной Forward до нового перехода. Информационные страницы и их черновики пока остаются в приложении. Резервный режим сохраняет прежний механизм. Проверка на устройствах отложена.


## M04c4a — managed queue editor scope

The persistent queue editor now has a named child UiNavigationScope of the primary Home, with two entries (playback and editing). Queue-tab and Done controls submit typed commands rather than mutating the editor independently. Native Back still gives overlays, focus and deletion mode precedence; explicit Done addresses the child with Control source and skips deletion-mode interception. The child presenter applies the existing editor state and restores selection, deletion mode, saved playback/editor scroll position and feed after a failed or cancelled transition. Active drag and selection operations reject navigation. The parent commit retires the child branch when opening a primary panel; a subsequent editor request resets a stale scope before opening. Queue entries no longer enter PlayerForwardHistory in owned mode. Legacy comparisons retain the existing controls. The portable test exercises actual managed child precedence, Back/Forward, failed apply rollback and retired branch isolation. Native scroll restoration is best effort; transient drag and swipe gestures are not replayed. Device acceptance remains deferred.

## M04c4a — дочерняя область редактора очереди

Постоянный редактор очереди получает именованный UiNavigationScope внутри Home с двумя записями (воспроизведение и редактирование). Кнопки очереди и «Готово» отправляют типизированные команды, не изменяя состояние самостоятельно. Нативный Back сначала обрабатывает оверлей, фокус и режим удаления; «Готово» адресует дочернюю область напрямую. Presenter использует существующий контрол и восстанавливает выделение, режим удаления, сохранённую позицию прокрутки и выбранную ленту при откате. Активное перетаскивание и операция над выделением препятствуют переходу. При успешном открытии основной панели ветка очереди отключается; следующая явная команда открывает новую ветку после сброса. Записи редактора очереди больше не попадают в локальную историю штатного режима. Тест проверяет реальные дочерние области, Back/Forward, откат и изоляцию отключённой ветки. Нативная прокрутка восстанавливается по возможности; незавершённые жесты не воспроизводятся.


## M04c4b — managed palette editor scope

Settings palette editing uses a named two-entry child scope, attached only to the current settings panel. The existing overlay surface remains in place; ordinary overlay Back dismisses a nested dropdown first but does not close the managed palette itself. Open, Cancel and Save submit child commands. Save carries the accepted colors only for that explicit close and updates the settings draft/preview (not persistent preferences); physical Back discards the palette draft. A failed or cancelled transition restores the same editor instance and previous settings draft, including a failed Save preview. A lifecycle-driven forced dismissal retires its branch rather than leaving a stale active child. Replacing the settings panel also retires the branch. Portable tests exercise actual child routing with a simulated overlay, failed close and branch isolation. MAUI overlay reattachment and focus remain native acceptance tasks. Legacy mode retains the existing controls.

## M04c4b — дочерняя область палитры

Редактор палитры получает именованную историю из двух записей, действующую только для текущей панели настроек. Существующий оверлей сохраняется; Back сначала закрывает вложенный выпадающий список, а саму палитру закрывает её область навигации. Открытие, отмена и сохранение отправляют команды дочерней области. Сохранение передаёт цвета только своему переходу и изменяет черновик настроек и предпросмотр, не постоянное хранилище; системный Back отбрасывает черновик палитры. При ошибке/отмене восстанавливаются тот же экземпляр редактора и прежние настройки. Принудительное закрытие при жизненном цикле и замена панели настроек отключают устаревшую ветку. Переносимый тест проверяет маршрутизацию с имитацией оверлея, ошибку закрытия и изоляцию истории. Нативное повторное подключение и фокус требуют итоговой проверки.


## M04c4c1 — detached preparation of import/library trees

Before moving the import history into a child scope, separate asynchronous folder preparation from publication. PreparedLibraryTree snapshots expansion intent, reads the root and expanded descendants into detached dictionaries, checks cancellation before and after each provider operation, and does not reread cyclic/repeated folder IDs. Collapsed folders remain lazy. TrackLibraryPanel constructs candidate rows and resolves selection before replacing the live model on the UI owner. A failed descendant read or cancellation during preparation therefore preserves the prior listings, expansion, selection and query. Native scroll failure after publication is reported separately from a directory-read failure. Existing import history and picker semantics are unchanged in this step. Portable regression tests cover laziness, repeated/cyclic IDs, pending/failing descendants, late completion after cancellation, pre-cancelled work and retry. This is not yet a reversible MAUI activation: exceptions while publishing the visual tree and device scroll restoration still require the next integration step.

## M04c4c1 — независимая подготовка дерева импорта

Перед передачей истории папок дочерней области разделены асинхронное чтение и публикация. PreparedLibraryTree копирует состояние раскрытия, читает корень и раскрытых потомков в отдельные словари, проверяет отмену до и после каждого чтения и не читает повторяющиеся или циклические идентификаторы. Свёрнутые папки остаются ленивыми. TrackLibraryPanel формирует строки и определяет выделение до замены текущей модели на UI-потоке. Ошибка чтения потомка или отмена подготовки не изменяет текущие словари, раскрытие, выделение и поисковый запрос. Ошибка нативной прокрутки после публикации не считается ошибкой чтения. История импорта и поведение выбора папки пока прежние. Тесты покрывают ленивость, циклы, ожидание и отказ потомка, позднее завершение после отмены, предварительную отмену и повторную попытку. Это ещё не полностью обратимая визуальная активация: исключения при публикации MAUI-дерева и нативное восстановление прокрутки остаются для следующего этапа.


## M04c4c2 — managed import root scope

The selected external import root and saved library form a named two-entry child scope. A replacement folder replaces the import entry, preserving saved-library Back. Expanded folders remain a tree, not navigation entries. Picker completion submits the managed command after releasing its busy guard. The presenter prepares detached rows with linked cancellation, reserves the panel until activation disposal, and restores the previous rows, listings, selection, query, editing and scroll intent on rollback. Derived metadata, size and search caches are rebuilt rather than retained. Transient editing/catalog Back remains ahead of import history. A busy library blocks root departure; parent replacement retires the child branch. Managed import entries no longer enter local forward history. Portable tests exercise the real scope with replacement, failure, Back/Forward and parent retirement; native visual publication and scroll parity still require acceptance.

## M04c4c2 — дочерняя область импорта

Медиатека и выбранная внешняя папка образуют именованную историю из двух записей. Новая папка заменяет запись импорта, сохраняя Back в медиатеку. Раскрытие дерева не становится отдельным экраном. После выбора папки команда отправляется после освобождения флага занятости. Presenter готовит независимые строки с объединённой отменой, удерживает панель до освобождения активации и при откате возвращает прежние строки, словари, выделение, запрос, режим редактирования и намерение прокрутки. Производные кеши пересоздаются. Режим редактирования и каталог композиций обрабатывают Back раньше истории импорта. Занятая медиатека блокирует уход с основной панели; замена панели отключает дочернюю ветку. Локальная история больше не хранит маршруты импорта в штатном режиме. Переносимые тесты используют реальную область библиотеки с имитацией визуального представления. Нативное отображение и прокрутка требуют проверки.


## M04c4d1 — reversible information-page lifecycle

The existing information host keeps its real page instances through an attempted transition. Opening and closing a page now separate reversible visual presentation from post-commit graphics release, result callbacks and viewport restoration. A failed pop restores the same covered page, visibility and active chart without firing the retired page's callback. A failed push removes the candidate and restores the covered page or primary panel. Cleanup failures are isolated from the successful visual change. Metadata Save is acknowledged by the editor's committed close callback, not before removal; a failed close leaves the editor result pending. Portable tests exercise transition ordering, failed pop, exact instance restoration, committed result acknowledgement and double failures. This is a preparatory step: the existing information stack and draft confirmation still own navigation. Actual MAUI attachment and viewport restoration require device acceptance. The next step will register the information presenter with UiNavigationScope.

## M04c4d1 — обратимый жизненный цикл информационных страниц

Хост информационных страниц сохраняет экземпляры представлений до результата перехода. Открытие и закрытие разделяют обратимую визуальную операцию и последующее освобождение графики, завершение результата и восстановление прокрутки. При неудачном закрытии возвращается та же страница, её видимость и активная диаграмма без вызова обратного вызова закрытия; при неудачном открытии восстанавливается предыдущая страница или основная панель. Ошибки очистки изолированы от успешного изменения. Результат сохранения метаданных подтверждается после фактического удаления редактора, а не до него. Переносимые тесты проверяют порядок, откат, идентичность экземпляров, подтверждение результата и двойное исключение. Это подготовительный этап: существующий стек и подтверждение черновика пока остаются владельцами навигации. Нативное присоединение и прокрутка требуют проверки.


## M04c4d2a — deferred information activation

The live push/pop paths prepare a one-shot owner-thread activation. Apply, Rollback and Commit are distinct operations. Cancellation after Apply restores the same editor without retiring its graphics or completing its result; cancellation before Apply abandons only the unused candidate. Validation rejects a stale covered page/panel without restoring over it. Repeated commit/rollback do not repeat side effects. Existing synchronous entry points execute the same activation immediately. Portable checks cover pre-apply abandonment, post-apply cancellation, stale preparation and late/duplicate commit. Information scope registration and Forward recreation of result-bearing pages are not implemented yet; native acceptance remains deferred.

## M04c4d2a — отложенная активация информационной страницы

Открытие и закрытие используют одноразовую активацию на потоке владельца. Apply, Rollback и Commit разделены. Отмена после отображения возвращает прежний редактор без освобождения графики и завершения результата, отмена до отображения освобождает только неиспользованный кандидат. Проверка отклоняет устаревшую подготовку без восстановления поверх новой страницы или панели. Повторные откат и подтверждение не повторяют побочные эффекты. Синхронные входы используют ту же активацию сразу. Переносимые проверки покрывают отмену до и после Apply, устаревшую подготовку и повторное/запоздалое подтверждение. Регистрация информационной области и повторное открытие страниц с ожидающим результатом ещё не реализованы. Нативная проверка отложена.


## M04c4d2b — information departure guard and coordinator activation adapter

Separate draft confirmation from page mutation. The exact current editor owns a cancellable, non-reentrant departure guard; a clean draft needs no dialog, a stale confirmation cannot approve a replacement page, and cancellation dismisses only its own confirmation overlay. Save is admitted only from the current valid editor, outside pending discard. The editor's pageClosed notification now runs on committed removal rather than failed or cancelled cleanup. InformationNavigationActivation implements IUiNavigationActivation with owner dispatch, rollback and abandonment before apply; PrepareInformationPageClose exposes the exact page's prepared close. Portable checks cover duplicate, stale, refused and cancelled confirmation and retry. The owned workspace still uses existing information routing until the async open and result-close commands are wired into the managed scope; no competing history is registered in this step.

## M04c4d2b — проверка выхода и адаптер активации

Подтверждение черновика отделено от изменения страницы. Текущий редактор владеет отменяемой проверкой без повторного входа; неизменённый черновик не требует диалога, устаревшее подтверждение не разрешает закрыть новую страницу, отмена закрывает только собственный диалог. Save доступен только для текущего корректного редактора вне подтверждения удаления. Уведомление pageClosed выполняется после фактического удаления. InformationNavigationActivation реализует IUiNavigationActivation с диспетчером владельца, откатом и освобождением до Apply; PrepareInformationPageClose готовит закрытие точной страницы. Тесты покрывают повторный запрос, отказ, устаревшее подтверждение, отмену и повторную попытку. Маршрутизация пока прежняя до подключения асинхронных команд открытия и закрытия результата к управляемой области; второй стек не создаётся.


## M04c4d2c — managed text information scope

Diagnostics history, error history and saved-report previews now open a real named UiNavigationScope under settings. The presenter creates a detached text page on the owner, applies or rolls back via InformationNavigationActivation, and refreshes the window only after commit. Header Back addresses that scope explicitly; native Back honors overlays first and cannot close settings while the report is selected. Closing retires the report branch; history retains only a boolean address and does not retain large report strings or detached views. Forward recreation is intentionally deferred. If a legacy editor temporarily covers a managed text page, the text scope is inactive until its exact instance is visible again; force-close also retires it. Existing recording, artist, storage and result-bearing editor routing remains unchanged. Portable checks use the real coordinator and activation adapter for overlay priority, covered-page isolation, failed pop, retry and parent Back/Forward. Native UI acceptance remains deferred.

## M04c4d2c — управляемая область текстовых страниц

История диагностики, ошибки и просмотр сохранённого отчёта используют именованный UiNavigationScope внутри настроек. Presenter создаёт независимую страницу на потоке владельца, применяет или откатывает её через InformationNavigationActivation и обновляет окно после подтверждения. Кнопка Back адресует область явно; нативный Back сначала обрабатывает оверлей и не закрывает настройки поверх отчёта. Закрытие отключает ветку: история хранит только логический адрес, не большой текст и не закрытое представление. Повторное открытие через Forward отложено. Если прежний редактор временно перекрывает страницу, область отключена до возврата того же экземпляра; принудительное закрытие тоже отключает её. Маршруты записи, исполнителя, хранилища и редактора с результатом пока прежние. Переносимые проверки используют реальный координатор и адаптер для оверлеев, перекрытой страницы, отказа закрытия, повторной попытки и Back/Forward родителя. Нативная проверка отложена.


## M04c4d2d — shared nested catalogue information scope

Extend the diagnostic information scope to recording metadata, artist profiles, related recordings, storage breakdown and analysis details. All non-result information routes share scalar entry IDs and a bounded history (50 live pages plus base). Candidate views are prepared separately, indexed only after commit, and removed from the live index on committed close. The exact visual predecessor must match the next history address before a pop. Browsing above a legacy metadata editor remains legacy until its result-close protocol is migrated; the managed scope is inactive while covered. Forward recreation remains deliberately unsupported, not a second local history. Artist and related-recording lifetimes are released when abandoned or closed. Existing legacy rendering remains available; portable real-coordinator tests cover nested identity, failure and retirement. Device verification is deferred.

## M04c4d2d — единая вложенная область каталога

Область диагностики расширена на сведения о записи, исполнителях, связанных записях, хранилище и анализе. Все информационные маршруты без результата используют идентификаторы и ограниченную историю (50 страниц плюс основание). Представления индексируются только после подтверждения и удаляются после закрытия. Перед Back проверяется соответствие реального предшественника адресу истории. Просмотр поверх прежнего редактора метаданных сохраняет старый маршрут до переноса протокола результата; перекрытая область неактивна. Восстановление Forward пока не поддерживается, второй локальный стек истории не создаётся. Ресурсы исполнителей и связанных записей освобождаются при отказе от кандидата или закрытии. Тесты проверяют вложенность, идентичность, ошибки и освобождение страниц через реальный координатор. Проверка на устройствах отложена.


## M04c4d2e — managed metadata result and nested storage

The metadata editor and its awaiting storage page now submit candidates to the same managed information scope. The editor's application-owned result survives nested navigation: the library's current result session would cancel on a different current entry, so it is not used for this multi-page workflow. Normal Back invokes the exact editor's asynchronous discard guard; an explicit Save carries its exact-page approval and commit callback in the command's ExecutionContext, not a mutable global Save flag. The result is acknowledged only after the history commit and page removal. Cancellation unwinds the owning branch through managed closes; window teardown remains responsible for forced removal. Legacy configurations retain the same reversible presentation without the coordinator. Portable regression checks cover covering and restoring an editor, refused discard, failed Save and a later Back without its payload. No Forward reconstruction of a completed result is implemented.

## M04c4d2e — управляемый редактор и результат

Редактор метаданных и ожидающая закрытия страница хранилища используют единую информационную область. Результат редактора принадлежит приложению и сохраняется при вложенных переходах: текущая result-сессия библиотеки отменяется при изменении активной записи. Обычный Back вызывает асинхронную проверку черновика точного редактора; Save передаёт проверку и подтверждение через контекст конкретной команды, не общий флаг. Результат подтверждается после фиксации истории и удаления страницы. Отмена закрывает принадлежащую результату ветку через координатор; принудительное завершение окна остаётся отдельной операцией. Прежняя конфигурация без координатора использует обратимую презентацию. Проверки покрывают перекрытие редактора, возврат, отказ от отмены изменений, ошибку Save и последующий Back без прежнего результата. Forward завершённой сессии пока не реализован.

The follow-up review links explicit Save cancellation to the coordinator command, captures its intent before owner dispatch, keeps cancelled editors dismissible, distinguishes rejected editor admission from user discard, and defers forced managed page removal until navigation shutdown joins. Tests additionally cover cancellation after apply and a committed Save.

Дополнительная проверка связывает отмену Save с командой координатора, захватывает намерение до диспетчеризации, сохраняет возможность закрыть отменённый редактор, отличает отказ открытия от пользовательской отмены и откладывает принудительное удаление управляемых страниц до завершения навигации. Добавлены проверки отмены после Apply и успешного Save.


## M04c4d3a — bounded information Forward replay

Forward now reconstructs ordinary diagnostic text, nested storage and analysis pages from typed data-only descriptors, never detached views or callbacks. Diagnostic text snapshots are capped at 32,768 UTF-16 code units per entry; larger reports remain non-replayable. Storage and analysis retain report metadata, not audio/artwork. Result-bearing storage and metadata editor pages are replay barriers. Closing a non-replayable owner drops its forward descendants, new navigation prunes discarded history, and a committed parent change or new palette branch retires the report branch. The settings base remains selected only for an available report replay and permits parent departure. Failed replay restores presentation and can retry. Recording, artist and related-recording replay still requires separate data-loading factories. Portable checks cover fresh instances, failure/retry and parent departure; device acceptance is pending.

## M04c4d3a — ограниченное восстановление Forward

Обычные текстовые отчёты, вложенные сведения о хранилище и анализе восстанавливаются из типизированных данных без закрытых представлений и обработчиков. Текст ограничен 32 768 кодовыми единицами UTF-16 на запись; более крупные отчёты пока не воспроизводятся. Хранилище и анализ удерживают метаданные, не звук или обложки. Редактор и ожидающая результата страница хранилища являются барьерами восстановления. Закрытие невосстанавливаемого владельца удаляет его будущую ветку; новый переход очищает отброшенные адреса; изменение родителя или открытие палитры завершает ветку отчёта. Основание настроек активно только при доступном Forward и пропускает выход к родителю. Ошибка восстановления допускает повтор. Записи, исполнители и связанные записи требуют отдельных фабрик загрузки. Проверки покрывают создание нового экземпляра, ошибку и повтор, выход к родителю. Проверка на устройствах отложена.


## M04c4d3b — asynchronous catalogue replay

Recording and related-recording replay descriptors keep only the local path; artist replay keeps the stable catalog ID and name. The presenter reloads current data with the navigation token, builds a detached candidate on the owner, revalidates the origin, and commits it using the same reversible activation. Artist and related list initialization starts after commit with the page lifetime, not the command token. Deleted files or missing artist IDs reject replay without publishing a replacement. No catalogue trees, artwork, view instances or result callbacks are retained by descriptors. Base replay is available on the same settings, saved-library or home surface; opening a new queue/import/palette branch retires the prior replay. External import roots, open queue editors and tracks without a local catalogue identity are not replayable at the base. Completed editor sessions remain barriers. Native verification pending.

## M04c4d3b — асинхронное восстановление каталога

Адрес записи и связанных записей хранит только локальный путь, исполнитель — идентификатор и имя. Presenter повторно загружает актуальные данные с токеном команды, создаёт отдельную страницу на потоке владельца, проверяет родителя и применяет обратимую активацию. Загрузка списков исполнителя и связанных записей начинается после Commit с токеном страницы. Удалённый файл или отсутствующий идентификатор исполнителя отклоняет Forward. История не удерживает деревья, обложки, представления или callbacks результатов. Восстановление от основания доступно на том же экране настроек, сохранённой медиатеки или плеера; новые ветки очереди, импорта и палитры удаляют прежнюю ветку. Внешние папки импорта, открытый редактор очереди и треки без локального адреса не восстанавливаются от основания. Завершённый редактор метаданных остаётся барьером. Проверка на устройствах отложена.


## M04c5 — single managed history and report marker route

The normal owned-workspace build no longer compiles PlayerForwardHistory, its route descriptors, legacy primary open/close methods or event-based history recording. Native and programmatic Back/Forward use the coordinator exclusively; the input bridge retains only transient overlay/focus/library handling and does not register a fallback Forward callback in production. The legacy package configuration still compiles and tests its history independently. The report marker panel was the remaining direct primary open: it now uses a one-shot managed route, rejects Forward recreation, and validates the exact panel before saving or dismissing it. Closing it is supported in both builds. A committed information branch opened from Home suppresses stale primary Forward; queue opening continues to do the same. No change to report format or audio processing. Native acceptance remains pending.

## M04c5 — единая история и маршрут отметки отчёта

Штатная конфигурация Workspace больше не компилирует PlayerForwardHistory, его адреса, прямое открытие/закрытие основных панелей или запись истории из событий. Нативный и программный Back/Forward идут через координатор; мост оставляет только временные слои оверлеев, фокуса и медиатеки, без резервного Forward в production. Прежняя конфигурация по-прежнему отдельно компилирует и проверяет свою историю. Редактор отметки отчёта оказался последней прямой основной панелью: он использует одноразовый управляемый маршрут, не восстанавливается через Forward и проверяет точный экземпляр при сохранении и закрытии. Закрытие поддерживается и в прежней конфигурации. Подтверждённое открытие информационной ветки с Home блокирует устаревший основной Forward, как и открытие очереди. Формат отчётов и аудио не изменены. Проверка на устройствах отложена.


## M04c6 — navigation audit: branch ownership and shutdown admission

Requests to queue/palette/import previously discarded information replay before the sibling transition succeeded. During sibling preparation the empty information branch is temporarily unselected; only a committed opening retires its descriptors. Failed or cancelled sibling admission retains prior information replay. Opening information retires a closed sibling history but preserves an actually open queue/palette/import surface underneath it. Palette Save captures the command-local payload before native owner dispatch; rollback executes even during window shutdown. Managed information open/close no longer fall through to direct legacy mutations if the coordinator is detached. Forced cleanup after joining navigation remains separate. Portable coordinator tests exercise failed sibling presentation, retry and committed retirement. The two-command reset/open for a new information branch still needs further transactional review; native device acceptance remains outstanding.

## M04c6 — аудит навигации: владение веткой и остановка

При запросе очереди, палитры или импорта история сведений раньше удалялась до успешного перехода. Во время подготовки соседней области пустая ветка временно не выбирается, но данные удаляются только после подтверждённого открытия. При ошибке/отмене прежний Forward сохраняется. Открытие сведений отключает закрытую соседнюю историю, сохраняя действительно открытый редактор или импорт под страницей. Save палитры захватывает данные команды до нативной диспетчеризации; откат выполняется и при остановке окна. Открытие и закрытие сведений в управляемой конфигурации не переходят к прямой мутации при отключённом координаторе; принудительная очистка после его завершения остаётся отдельной. Переносимые проверки покрывают неудачный переход к соседней области, повтор и подтверждённое удаление ветки. Последовательность Reset/Navigate новой информационной ветки требует отдельной проверки атомарности; необходима проверка на устройствах.


## M05a — shared native input and fullscreen routing

The owned workspace now attaches the library UiWindowsInputAdapter to the native root, using the exact same UiInputRouter as Android and managed navigation. The old Windows subclass and PreviewKeyDown adapter compile only in compatibility builds. Shared Windows chrome receives the router; the fallback caption registers Escape/Cancel in the same Focus/Workspace layers instead of creating a second Escape accelerator. F11 remains a local window action. Native handlers are removed on window destruction (the library also handles native Closed). Android keeps its existing lifecycle-aware adapter and no longer falls back to the application's overlay callback in the managed configuration if the router is absent. Existing long-Back policy remains unchanged. Portable press-tracker checks cover repeats, cancellation, Alt+Right and Escape gesture preservation. WinUI client-area side buttons, Alt shortcuts, fullscreen priority, non-client caption side buttons and driver-generated WM_APPCOMMAND need device testing: the shared adapter does not explicitly hook the latter two message paths.

## M05a — общий нативный ввод и полноэкранный режим

Управляемая конфигурация подключает UiWindowsInputAdapter библиотеки к нативному корню с тем же UiInputRouter, что используют Android и координатор. Старый Windows subclass и PreviewKeyDown компилируются только в совместимой сборке. Общий заголовок получает маршрутизатор; резервный заголовок регистрирует Escape/Cancel в тех же слоях Focus/Workspace вместо второго Escape-акселератора. F11 остаётся локальной оконной командой. Обработчики удаляются при Destroying (библиотека также обрабатывает Closed). Android сохраняет адаптер жизненного цикла, но без прямого fallback оверлея в управляемой конфигурации. Политика удержания Back не меняется. Переносимые проверки покрывают повторы, отмену, Alt+Right и исходный жест Escape. Нужна проверка на устройствах боковых кнопок, Alt, fullscreen, боковых кнопок над заголовком и WM_APPCOMMAND драйверов: последние два пути не перехватываются явно общим адаптером.


## M05b — native input lifetime and compatibility follow-up

Managed Windows and Android input attachment is now retried on activation if native content was not ready at creation. Repeated activation does not attach another adapter to the same window/root or activity. Windows replacement detaches the old root and visibility event; destruction unregisters retries before releasing input. Android returns an exact-adapter release action so late window destruction cannot detach a different activity adapter, and managed DispatchKeyEvent has no legacy overlay fallback. Existing package version remains unchanged. The optional native Windows mouse message backend is tracked in Laveyana.Maui.UI PR #76; it must pass its own CI and be released before LavPulse can opt in. Native message coverage and physical-device input acceptance remain open.

## M05b — жизненный цикл нативного ввода

Подключение Windows/Android повторяется при активации, если при создании не был готов нативный корень. Повторная активация не создаёт ещё один адаптер для того же окна/корня или Activity. Windows отключает предыдущий корень и событие видимости при замене, при Destroying отменяет повторные попытки до освобождения ввода. Android возвращает действие освобождения точного адаптера, чтобы позднее уничтожение старого окна не отключало другой адаптер; управляемый DispatchKeyEvent не имеет прежнего fallback оверлеев. Версия пакета не изменена. Дополнительный режим нативных сообщений Windows разработан в Laveyana.Maui.UI PR #76; подключение требует успешного CI и публикации новой версии. Проверка аппаратного ввода на устройствах остаётся открытой.


## M06a — shared centered message overlays

Attach the window's UiOverlayHost to the same coordinator/router. Ordinary centered confirmations and notifications now use modal sessions when no legacy action/detail overlay is already open. Preserve themed content and scrollable messages; use the shared host for placement, modal blocking, focus and Back. Accept only the exact session's successful programmatic close with no cleanup error; token cancellation closes that session, not a later dialog. Legacy action/detail overlays are mutually excluded while a shared message is active, and the old backdrop dims only legacy surfaces. Dialogs requested inside a legacy overlay remain on the existing path until the custom surfaces migrate. Shared host owns its own scrim, which may differ visually from the player's configured backdrop. Portable checks cover stale, duplicate and failed acceptance; actual native focus, resizing, modal layout and navigation guard interaction require device validation.

## M06a — общие центрированные диалоги

UiOverlayHost окна подключён к тому же координатору и маршрутизатору. Обычные подтверждения и сообщения используют модальные сессии, если прежний action/detail-оверлей не открыт. Сохранены оформление и прокрутка текста; позиционирование, блокировка, фокус и Back принадлежат библиотеке. Положительный ответ возможен только после успешного программного закрытия точной сессии без ошибки очистки; отмена закрывает только свою сессию. Старые оверлеи не открываются поверх общего сообщения, старый backdrop затемняет только прежние поверхности. Диалоги внутри старого оверлея пока используют прежний путь. Затемнение общего модального слоя может отличаться от настройки игрока. Переносимые проверки покрывают устаревшие, повторные и неудачные подтверждения; нативные фокус, размеры, модальная компоновка и взаимодействие с проверкой выхода требуют проверки на устройстве.


## M06b — centered menus and element-anchored dropdowns

Ordinary centered action menus and dropdowns anchored to visible controls now use the same workspace modal session as messages, retaining the existing themed buttons, selection markers, icons, tint, scrollable content and explicit Back for centered menus. The library controls element-anchor placement and outside/Back dismissal. The action value is returned only after the exact session closes without cleanup failure. Shared messages and menus share one admission slot; legacy detail and custom surfaces cannot cover them. Point-anchored context menus and menus inside legacy editors keep their previous path: the current package accepts only element anchors. Native anchor geometry, focus and appearance remain acceptance tasks; the menu still creates one button per choice, as the old primary action menu did.

## M06b — центрированные меню и списки у элементов

Обычные центрированные меню действий и выпадающие списки у видимых контролов используют модальные сессии Workspace, сохраняя оформление, отметки выбора, иконки, цвета, прокрутку и кнопку «Назад» для центрированных меню. Библиотека управляет привязкой к элементу и закрытием по Back или нажатию снаружи. Значение возвращается только после закрытия точной сессии без ошибки очистки. Сообщения и меню используют общий слот допуска; старые detail/custom-поверхности не открываются поверх них. Контекстные меню по координатам и меню внутри старых редакторов пока остаются на прежнем пути: текущий пакет принимает только якорь-элемент. Требуется проверка нативной геометрии, фокуса и оформления. Как и прежнее основное меню, этот вариант создаёт кнопку для каждого пункта.


## M06d — 1.26.12.4 candidate integration

The source integration matrix pins the combined library release candidate a5a7814d0dad2321b91a0b17982f001ea3eb0d1a (Laveyana.Maui.UI #78), with EnableSharedUi126124=true. Published-package builds still use 1.26.12.3 until 1.26.12.4 is available. The feature automatically enables for package versions >=1.26.12.4 in the owned workspace, and rejects an explicit opt-in with an older package. For local compatible source builds pass -p:EnableSharedUi126124=true together with -p:LaveyanaMauiUiSource=... .

Point-based action menus translate PlayerView coordinates into the actual embedded workspace root; when no finite native mapping is available they keep the old point-menu path. Shared centered messages, dropdowns and point menus use the player's backdrop opacity, with live updates. On Windows the candidate configuration selects the exclusive native mouse compatibility backend (with the library's fallback to WinUI on installation failure). No published package default or app version changed yet. Native coordinate mapping, mouse/driver events and zero-opacity hit testing require hardware checks.

## M06d — подключение кандидата 1.26.12.4

Матрица source фиксирует объединённый кандидат библиотеки a5a7814d0dad2321b91a0b17982f001ea3eb0d1a (PR #78), EnableSharedUi126124=true. Пакетные сборки остаются на 1.26.12.3 до публикации 1.26.12.4. Для пакета >=1.26.12.4 новые API автоматически включаются в управляемом Workspace; явное включение со старым пакетом отклоняется. Для совместимого локального исходника передавайте -p:EnableSharedUi126124=true вместе с -p:LaveyanaMauiUiSource=... .

Меню по точке переводит координаты PlayerView в координаты настоящего вложенного корня Workspace; если преобразование недоступно, используется прежнее точечное меню. Общие диалоги и меню используют заданное в плеере затемнение с обновлением на лету. Windows в конфигурации кандидата выбирает исключительный нативный режим мыши, с возвратом к WinUI при отказе установки. Версия приложения и пакет по умолчанию пока не менялись. Нужна проверка координат, драйверных сообщений и hit testing при нуле на устройствах.


## M06e1 — editor child menus and desktop list settings

The inline metadata token menu uses the shared element-anchored choice session where no legacy parent overlay is active. Move, expand, split, copy and remove execute after the selected session closes; the exact original chip, panel, index and text must still be current. Focus restoration cannot silently redirect an action to another token. The compatibility token menu also validates the original target after dismissal. Unavailable move directions are omitted in the shared menu instead of rendering disabled arrows. Windows/Mac Catalyst list search/sort settings now use a shared anchored detail session with the existing live settings content and explicit Done. Android/iOS retain the old responsive bottom sheet because the shared host does not yet expose equivalent placement. Metadata review waits for a live shared action session as well as previous editor/action results instead of replacing it. The navigation-owned palette editor remains on the existing route: the shared modal input target consumes Back before the navigation scope. Native editor focus, selection restoration and mobile sheet migration remain acceptance/follow-up work.

## M06e1 — дочерние меню редакторов и настройки списков на ПК

Меню текстовых блоков метаданных использует общую сессию у элемента, если нет старого родительского оверлея. Перемещение, раскрытие, разделение, копирование и удаление выполняются после закрытия выбранной сессии и проверки исходного блока, панели, индекса и текста. Восстановление фокуса не перенаправляет действие на другой блок. Совместимое меню также проверяет исходную цель. В общем меню невозможные направления перемещения скрыты вместо отключённых стрелок. На Windows/Mac Catalyst настройки поиска и сортировки используют общую привязанную сессию с прежним содержимым и кнопкой «Готово». Android/iOS сохраняют адаптивный нижний лист до появления эквивалентного размещения. Редактор метаданных ожидает активную общую сессию, а не вытесняет её. Палитра пока использует прежний навигационный маршрут: модальный обработчик общего хоста перехватывает Back до области навигации. Требуются проверки фокуса, восстановления выделения и перенос мобильного листа.


## M06e3 — navigation-owned palette and responsive list sheets (source candidate)

Source CI pins library PR #79 at a101a158d400f33789ba9513ba98d86c8605a30f and enables EnableSharedAdaptiveOverlays together with EnableSharedUi126124. The published package default is unchanged; explicit activation without compatible source is rejected. Mobile list settings use AdaptiveBottomSheet and retain live content across orientation changes. The palette presenter opens a shared navigation-owned modal and retains the same editor instance for rollback. Direct presenter close synchronously releases the exact session; an older asynchronous completion cannot clear a reopened editor. Child dropdowns can open only from the active custom modal's own visual subtree. Compatibility paths remain. The candidate does not reproduce old detail reveal/slide animations; native keyboard, safe-area, focus and rollback acceptance are outstanding.

## M06e3 — управляемая палитра и адаптивные панели (кандидат из исходников)

Source CI фиксирует PR #79 библиотеки a101a158d400f33789ba9513ba98d86c8605a30f и включает EnableSharedAdaptiveOverlays вместе с EnableSharedUi126124. Пакет по умолчанию не меняется; явное включение без совместимого исходника отклоняется. Мобильные настройки списка используют AdaptiveBottomSheet, сохраняя содержимое при повороте. Presenter палитры открывает общий навигационно управляемый модальный слой и сохраняет экземпляр редактора для отката. Прямое закрытие Presenter синхронно освобождает точную сессию; устаревшее асинхронное завершение не очищает повторно открытый редактор. Дочерние списки допускаются только из поддерева активного модального редактора. Совместимые пути сохранены. Старые анимации появления/слайда не воспроизводятся; клавиатура, safe area, фокус и откат требуют проверки на устройствах.


## M06f1 — persistent feedback wheel and captured-pointer safety

Right-click feedback now uses the common modal host in owned workspace builds, retaining the existing wheel drawing, sector hit testing, header and animation clock. Its surface fills the usable overlay viewport (8 DIP edge margin from the common host). The held gesture continues on the previous host because disabling its initiating control would risk losing native pointer capture. Both paths use validated native coordinate conversion; invalid or unmeasured geometry clears the old anchor and cannot commit a held choice. Feedback is published once, after the exact wheel accepts dismissal and the presentation completes, using the originally captured track/frame. Rejected admission releases graphics as well; repeated cleanup is safe. Portable tests exercise scaled coordinates, outside-control pointer positions, invalid geometry and exact-once selection. The persistent path has no legacy card fade; physical held capture, focus, near-edge geometry and lifecycle behavior require native acceptance. The hold path remains a migration prerequisite, not retired.

## M06f1 — постоянное радиальное меню и безопасность захваченного указателя

Открытие меню правой кнопкой мыши в управляемом Workspace использует общий модальный хост, сохраняя отрисовку, попадание в секторы, заголовок и общий кадровый цикл. Поверхность занимает доступную область хоста (отступ 8 DIP). Удержание пока остаётся на прежнем хосте: отключение исходного контрола может потерять нативный захват. Оба пути используют проверяемое преобразование координат; невалидная геометрия сбрасывает старый якорь и не подтверждает жест. Оценка публикуется один раз после принятого закрытия точного меню и завершения презентации, для исходно захваченного трека/кадра. При отклонённом открытии графика тоже освобождается, повторная очистка безопасна. Переносимые тесты покрывают масштаб, координаты вне кнопки, некорректную геометрию и однократное подтверждение. Прежнее затухание карточки не перенесено; нативный захват, фокус, расположение у края и жизненный цикл требуют проверки. Путь удержания ещё не удалён.


## M06f3 — held feedback on the captured-pointer source candidate

Source CI pins library PR #80 at dce76e21bb57338fb60fae360e43c703395038bc and opts into EnableSharedCapturedPointerOverlays together with the prior overlay flags. In this build, both the held and persistent feedback wheel use UiOverlayHost. The held session uses PointerCaptureOwner and full-viewport placement without disabling or refocusing the initiating graphics control; the persistent session remains a normal modal. Existing native TimelineInput adapters own the pointer. Reject release/movement from a completed session, a different trigger, or while player visuals are suspended. Hiding the player stops wheel input and dismisses its session. Windows pointer release and Android parent-interception cleanup execute even if a gesture callback throws. Published-package builds keep the legacy held path until the new library contract is available and accepted. Tests cover late and failed feedback selections and dependency opt-in. Native capture survival, new-gesture blocking, focus/accessibility limitations, resize and animation must be accepted on devices; the legacy reveal/fade is not restored by this change.

## M06f3 — удержание на общем хосте в исходной конфигурации

Source CI фиксирует PR #80 библиотеки dce76e21bb57338fb60fae360e43c703395038bc и включает EnableSharedCapturedPointerOverlays вместе с предыдущими флагами. В этой конфигурации и удержание, и постоянное радиальное меню используют UiOverlayHost. Удержание использует PointerCaptureOwner и полноразмерную поверхность без отключения исходного GraphicsView или переноса фокуса; постоянное меню остаётся обычным modal. Нативный захват принадлежит TimelineInput. Движение и отпускание игнорируются при завершённой сессии, другом исходном контроле или остановленных визуальных обновлениях. Скрытие плеера прекращает ввод и закрывает меню. Windows освобождает захват, Android снимает запрет перехвата родителем даже при исключении в обработчике жеста. Пакетные сборки сохраняют старое удержание до появления и приёмки нового API. Тесты покрывают запоздалый/неудачный выбор и флаги зависимостей. Нативный захват, блокировка новых жестов, ограничения фокуса/accessibility, размеры и анимации требуют проверки; прежнее затухание этим этапом не восстановлено.


## M06g1 — package-ready overlay contracts and shared reveal

Library release candidate #81 combines the merged adaptive and captured-pointer contracts in version 1.26.12.5. Source CI pins 338a416daf985a6995e15be3be16d4ec5ec8ce0e; the default published dependency stays at 1.26.12.3 until publication is verified. Selecting package 1.26.12.5 or later now enables both contracts automatically in owned mode. Each opt-out remains available and disables dependent features; the portable matrix covers older packages and source overrides. Ordinary shared choice cards, messages and settings sheets fade in on the existing display clock, with no second timer or geometric scale changes. An exact-session finish restores opacity after dismissal, cancellation or suspension without touching a later session. The palette and held wheel do not animate their geometry. Exit animation and native device acceptance remain outstanding; the old hosts are intentionally retained for compatibility and unmeasured point fallback.

## M06g1 — подготовка пакетов и общее появление оверлеев

Кандидат библиотеки #81 объединяет в 1.26.12.5 уже слитые адаптивный и захваченный режимы. Source CI фиксирует 338a416daf985a6995e15be3be16d4ec5ec8ce0e; пакет по умолчанию остаётся 1.26.12.3 до проверки публикации. Выбор пакета 1.26.12.5 и новее автоматически активирует оба контракта в управляемом режиме. Сохранены отдельные opt-out с отключением зависимых функций; матрица проверяет старые пакеты и исходные конфигурации. Общие меню, сообщения и панели настроек плавно появляются через текущий кадровый цикл без второго таймера и изменения геометрии. Завершение точной сессии восстанавливает прозрачность при закрытии, отмене или приостановке, не затрагивая следующую сессию. Палитра и удерживаемое кольцо не меняют геометрию анимацией. Анимация выхода и нативная приёмка остаются открытыми; старые хосты сохранены для совместимости и fallback при неизмеренных координатах.


## M06g2 — overlay/navigation admission audit

An asynchronous information-page open in owned workspace no longer dismisses a modal to gain admission. It rejects the request and abandons the detached candidate, preserving the active editor, including a navigation-owned palette. Managed information push/pop and primary panel activation revalidate overlay absence immediately before visual mutation, not only at navigation admission; prepared candidates can be abandoned without touching the old page. Explicit shutdown/legacy cleanup remains separate. A failed close of a still-live child shared session no longer falls through to closing its parent. With the point-anchor API enabled, an unavailable native coordinate mapping falls back to a centered shared menu instead of the legacy host. Older packages and genuinely legacy parent overlays retain their compatibility paths. Added regression coverage of a modal appearing after information transition preparation. This is not a full removal of the compatibility host. Exit animation is deferred: the shared host currently completes synchronous dismissal before navigation can continue, so delaying close or animating a detached card would change semantics. Native input, reentrant guard confirmation and device acceptance remain follow-up checks.

## M06g2 — аудит допуска навигации и оверлеев

Асинхронное открытие информационной страницы в управляемом Workspace больше не закрывает модальное окно ради допуска. Запрос отклоняется, неприсоединённый кандидат освобождается, активный редактор (включая навигационно управляемую палитру) сохраняется. Управляемые push/pop информационных страниц и применение основных панелей повторно проверяют отсутствие оверлея непосредственно перед изменением визуального дерева; подготовленный кандидат можно освободить без изменения старой страницы. Явная очистка при завершении и совместимый режим остаются отдельными. Неудачное закрытие ещё активной дочерней сессии не даёт разрешения закрыть родительскую. При включённом API координат и недоступном нативном преобразовании меню становится центрированным на общем хосте, а не переходит на старый. Старые пакеты и действительно старые родительские оверлеи сохраняют совместимый путь. Добавлена проверка появления модального окна после подготовки перехода. Это ещё не полное удаление старого хоста. Анимация выхода отложена: общий хост завершает синхронное закрытие до продолжения навигации, поэтому задержка закрытия или анимация отсоединённой карточки меняет семантику. Нативный ввод, повторный Back при ожидающем подтверждении выхода и приёмка на устройствах требуют дальнейших проверок.


## M06g4 — shared exit frame integration (source candidate)

Source CI pins library PR #82 f4b2048d0f43e320959fcc18d937c67b551dca7f and opts into EnableSharedOverlayExit. The published dependency remains unchanged. Ordinary messages, choices and list settings request a 150 ms modal scrim fade; original content detaches immediately. No visual factory or screenshot capture is supplied: the card itself is removed synchronously. The existing display clock drives the library's exit frames only while needed. Windows queues the visual removal outside the composition callback and rejects stale queued frames by generation and host identity. Suspending or stopping the player disconnects the clock and finishes any exit. Legacy builds, palette, and captured feedback remain unaffected. The additional build-mode checks cover explicit source opt-in and package rejection. Device rendering, full-card decorative fades, and cancellation of a pending navigation confirmation through repeated native Back remain follow-up work.

## M06g4 — подключение кадров выхода (исходный кандидат)

Source CI фиксирует PR #82 библиотеки f4b2048d0f43e320959fcc18d937c67b551dca7f и включает EnableSharedOverlayExit. Опубликованная зависимость не меняется. Обычные сообщения, меню и настройки списков запрашивают затухание модальной подложки за 150 мс; исходное содержимое отсоединяется немедленно. Фабрика визуальной копии и захват скриншота не используются: сама карточка удаляется синхронно. Текущий кадровый цикл вызывает API выхода только при необходимости. Windows выносит удаление визуального узла за callback композиции и отклоняет устаревшие кадры по поколению и экземпляру хоста. Приостановка и остановка отключают кадровый потребитель и завершают эффект. Совместимый режим, палитра и захваченный жест не меняются. Добавлены проверки opt-in из исходников и отклонения неподдерживаемого пакета. Нативный рендеринг, декоративная копия карточки и отмена ожидающего подтверждения повторным Back остаются дальнейшими задачами.


## M06g6 — metadata departure confirmation Back (source candidate)

Source CI pins library PR #83 at 98721c596bb246112b6d53e33ac6ca7aeaa96b36 and enables EnableSharedGuardDismissal. The existing public confirmation overloads retain ordinary input routing. The dirty metadata editor explicitly requests DismissWhileNavigationPending for its cancellable shared confirmation. Back/Cancel dismissed by the library is not a successful programmatic acceptance: the existing decision and departure guard return false, retain the editor and release the pending flag. A late Accept callback cannot act on a completed/cancelled session. If a legacy overlay already owns input in the opted-in build, decline departure instead of opening a second blocking legacy confirmation. Package defaults remain unchanged; ordinary confirmations, legacy mode and unrelated navigation retain existing semantics. Added configuration checks and a portable decision/dirty-guard regression. Native keyboard, mouse and system Back still need device acceptance.

## M06g6 — Back подтверждения выхода из метаданных (исходный кандидат)

Source CI фиксирует PR #83 библиотеки 98721c596bb246112b6d53e33ac6ca7aeaa96b36 и включает EnableSharedGuardDismissal. Публичные перегрузки подтверждений сохраняют обычную маршрутизацию. Редактор изменённых метаданных явно запрашивает DismissWhileNavigationPending для отменяемого общего подтверждения. Back/Cancel не является успешным программным согласием: прежний механизм решения и guard возвращают false, сохраняют редактор и снимают pending. Запоздалое нажатие согласия не действует на завершённую/отменённую сессию. Если в конфигурации с новым API ввод уже принадлежит старому оверлею, выход отклоняется вместо открытия второго блокирующего подтверждения. Пакеты по умолчанию не меняются; обычные подтверждения, legacy и другие команды сохраняют семантику. Добавлены проверки конфигураций и переносимый регрессионный сценарий решения и dirty-guard. Клавиатура, мышь и системный Back требуют нативной приёмки.


## M06g7a — unified package lifecycle contract

Library #84 prepares 1.26.12.6 from the updated master containing #81–83; source CI pins 3ca60cf4eb3d645baed2f22ecb94a8f26b2d799f. Selecting package 1.26.12.6 or later in owned mode now enables the independent exit and pending-guard contracts automatically. Exit additionally depends on the earlier point-era API, while guard dismissal does not. Older packages, explicit opt-outs and source builds retain their previous defaults. The default published pin stays at 1.26.12.3 until 1.26.12.6 availability and package consumption are confirmed. The portable evaluation matrix checks the transition without restoring an unpublished package. Legacy paths remain pending package and native acceptance; no publication is triggered from this change.

## M06g7a — единый пакетный контракт жизненного цикла

PR #84 библиотеки готовит 1.26.12.6 из обновлённого master с #81–83; source CI фиксирует 3ca60cf4eb3d645baed2f22ecb94a8f26b2d799f. Выбор пакета 1.26.12.6 и новее в управляемом режиме автоматически активирует независимые механизмы выхода и отмены ожидающего подтверждения. Выход дополнительно зависит от API 1.26.12.4, отмена подтверждения независима. Старые пакеты, opt-out и сборка из исходников сохраняют прежние значения. Пакет по умолчанию остаётся 1.26.12.3 до проверки доступности и использования 1.26.12.6. Переносимая матрица проверяет конфигурацию без восстановления неопубликованного пакета. Legacy сохраняется до пакетной и нативной приёмки; публикация этим изменением не запускается.


## M06g7b — exact workspace ownership and legacy admission cleanup

Shared overlay content can live beside PlayerView in the embedded workspace root, so a dropdown must not assume PlayerView ancestry. The point-era build registers the exact root with a weak owner and resolves a current, same-window owner through visual ancestry; registration is released on host stop. Direct PlayerView ancestry still takes precedence, and no global active-window fallback is used. Dropdowns in the shared palette can therefore reach their owning player and existing child-modal checks. Empty choices are rejected. Captured-pointer builds no longer fall back to the legacy feedback host when the shared host is unavailable; adaptive builds use the shared list settings path exclusively. Point-era builds compile out the old token chip menu. Old package and explicitly disabled feature paths remain available, including genuinely legacy custom parents. Portable tests exercise sibling ownership, reparenting, stop, duplicate claims and stale cleanup. The default package pin is unchanged pending verified NuGet availability; native device acceptance remains outstanding.

## M06g7b — точное владение Workspace и сокращение legacy

Содержимое общего оверлея может находиться рядом с PlayerView внутри корня Workspace, поэтому выпадающее меню не должно рассчитывать только на родительский PlayerView. Конфигурация API координат регистрирует точный корень со слабой ссылкой на владельца, разрешает актуального владельца в том же окне по визуальному дереву и снимает регистрацию при остановке хоста. Прямой родитель PlayerView сохраняет приоритет; глобальный поиск активного окна не используется. Выпадающие меню общей палитры могут получить своего владельца и пройти существующую проверку дочернего окна. Пустые списки отклоняются. Конфигурация захваченного указателя не переходит на старый хост оценок при недоступном общем; адаптивная конфигурация использует только общий путь настроек списка. В конфигурации API координат прежнее меню токенов исключено из компиляции. Старые пакеты, явно отключённые функции и действительно старые родительские редакторы сохраняют совместимый путь. Переносимые тесты проверяют соседние слои, перенос между корнями, остановку, повторное владение и запоздалую очистку. Пакет по умолчанию не меняется до подтверждения доступности NuGet; нативная приёмка необходима.


## M06g7c — owned package acceptance before public publication

The owned-package candidate workflow packs the exact library SHA used by source integration and builds the owned configuration with actual PackageReference, not project references. It tests portable regression checks and Windows/Android consumers, uses a dedicated NuGet cache and explicit source mapping, and verifies restored package types, versions and SHA-512 hashes against the locally packed files. It does not publish or require NuGet credentials. This closes the missing CI configuration between source and package-legacy; it is not confirmation of public NuGet availability. The default package pin remains unchanged until all three public packages can be restored. iOS and Mac Catalyst still use the existing source/legacy matrix until native acceptance.

## M06g7c — пакетная приёмка до публичной публикации

Owned-package workflow пакует точный SHA библиотеки из source CI и собирает управляемую конфигурацию через настоящие PackageReference, а не ProjectReference. Проверяются переносимые тесты, Windows и Android; используются изолированный NuGet-кэш и явное сопоставление источников. Типы, версии и SHA-512 восстановленных пакетов сверяются с локальными nupkg. Публикации и credentials не требуются. Это закрывает недостающую конфигурацию между source и package-legacy, но не подтверждает публичную доступность NuGet. Пин по умолчанию сохраняется до проверки всех трёх публичных пакетов. iOS и Mac Catalyst пока проверяются существующей матрицей.

## M06g7d — published package baseline

Normal builds now restore the three published 1.26.12.6 packages. In an owned Workspace this enables point placement, adaptive overlays, captured pointer input, exit frames and pending departure confirmation dismissal by default. Published-package CI uses the normal dependency path. The source and isolated package candidate checks remain available for the next library changes. Confirm overlay focus, pointer capture, layout and repeated Back on the target devices before deleting compatibility paths.

## M06g7d — переход на опубликованные пакеты

Штатная сборка восстанавливает три опубликованных пакета 1.26.12.6. Управляемый Workspace по умолчанию использует позиционирование по точке, адаптивные оверлеи, захват указателя, анимацию закрытия и отмену ожидающего подтверждения выхода. Пакетный CI проверяет штатный путь зависимостей. Проверки исходников и изолированного пакетного кандидата доступны для дальнейших изменений библиотеки. Перед удалением кода совместимости проверьте фокус, захват указателя, компоновку и повторный Back на целевых устройствах.


## M08 — accumulated library candidate

Both CI paths use library revision `0db81a6e74ff691b3d8b0991ba194e7fcb54995c`, which includes notification batches and theme resource cleanup. The candidate path builds from the source revision, maps the three package IDs to its isolated feed and compares the restored package hashes. Ordinary LavPulse builds still use the published package baseline.

## M08 — накопительный кандидат библиотеки

Обе проверки CI используют ревизию библиотеки `0db81a6e74ff691b3d8b0991ba194e7fcb54995c` с пакетным добавлением уведомлений и обновлением ресурсов темы. Проверка кандидата собирает указанную ревизию, направляет три идентификатора пакетов в изолированный источник и сверяет хеши восстановленных пакетов. Штатные сборки LavPulse используют опубликованные пакеты базовой версии.

## M01 — 1.26.12.7 package candidate

The source and package jobs pin the merge of library PR #88 at `2de0740e473f2ce6037e78e203557db5d39fcb99`. The isolated job packs this revision and uses the same version checks as an ordinary restore. A 1.26.12.7 or later package enables notification batches automatically. Older packages use the compatible path, and source checkouts opt in explicitly. The standard build uses the published 1.26.12.6 packages pending availability of the three 1.26.12.7 packages.

## M01 — пакетный кандидат 1.26.12.7

Обе матрицы используют коммит слияния PR #88 библиотеки `2de0740e473f2ce6037e78e203557db5d39fcb99`. Изолированная сборка упаковывает эту ревизию и проверяет те же условия версии, что и обычное восстановление пакетов. Пакеты от 1.26.12.7 автоматически включают пакетное добавление уведомлений. Более ранние пакеты используют совместимый путь. Для подключения исходников возможность включается явно. Штатная сборка использует опубликованные пакеты 1.26.12.6 до появления всех трёх пакетов 1.26.12.7.

## M09 — background operations under notification pressure

LavPulse tracks running operations independently of card admission. An import or export continues to publish progress and a terminal outcome when the overlay's running limit is reached. A hidden operation can obtain a card with its existing actions when it first waits for input. On completion, it tries to show a regular operation result and can fall back to a short summary if running slots are still occupied. Window shutdown invalidates the active handles before disposing the host.

## M09 — фоновые операции при заполнении уведомлений

LavPulse ведёт состояние операции независимо от наличия карточки. Если достигнут лимит работающих карточек, импорт и экспорт продолжают передавать прогресс и итог. При переходе к ожиданию ввода операция может занять освободившееся место и восстановить свои действия. При завершении она пробует показать обычный результат, а при занятых местах может показать короткую сводку. При закрытии окна рабочие уведомления очищаются до освобождения хоста.

## M15 — Android track row gestures

The Android row releases touch interception on the original parent before notifying application code of cancellation. Handler replacement clears native listeners and resets the row's click state. Check rotation, recycling during a swipe, a second finger, and vertical scrolling immediately after cancellation on a device.

## M15 — жесты строк Android

Строка Android возвращает перехват касания исходному родителю до передачи отмены коду приложения. При смене обработчика строка отписывается от нативных событий и восстанавливает состояние нажатия. На устройстве проверьте поворот, переиспользование строки при свайпе, второе касание и вертикальную прокрутку сразу после отмены.

## M13 — incremental preference writes

Player and equalizer preferences write only keys whose values differ from storage or need repair. The keys retain their existing formats. When a write fails partway through saving, a retry compares against storage again and persists the remaining changes.

## M13 — частичная запись настроек

Настройки плеера и эквалайзера записывают только изменённые или повреждённые значения. Ключи сохраняют прежние форматы. Если запись прерывается посередине, повторное сохранение сверяется с хранилищем и записывает оставшиеся изменения.

## M18 — accumulated 1.26.12.7 acceptance

The source and isolated package workflows use library PR #89 at `9d348da0f8b7c5e3ac5c36fa33448132449f8e32` to cover stable notification action buttons alongside the earlier batch and theme fixes. The existing legacy job also runs the portable checks with shared UI disabled, supplying MAUI Graphics directly for the ring geometry checks. The public default stays on the available 1.26.12.6 packages during acceptance.

## M18 — приёмка накопительной 1.26.12.7

Матрицы исходников и изолированных пакетов используют PR #89 библиотеки `9d348da0f8b7c5e3ac5c36fa33448132449f8e32` с переиспользованием кнопок уведомлений, ранее добавленной группировкой и исправлениями темы. Задание совместимого режима дополнительно запускает переносимые проверки с отключёнными интеграциями общей UI. Проверки геометрии кольца получают MAUI Graphics явно. Во время приёмки штатная сборка использует доступные пакеты 1.26.12.6.

## 1.26.12.7 release preflight

The source and isolated package workflows now pin the audited library revision `ff887da28103ee8824db24c4ed8cb6b8dc4ce99c`. If scan progress presentation fails, LavPulse cancels and joins the active track workers before releasing the batch. The caller receives both the original error and a cancellation callback error if both occur.

## Подготовка выпуска 1.26.12.7

Матрицы исходников и изолированных пакетов проверяют ревизию библиотеки `ff887da28103ee8824db24c4ed8cb6b8dc4ce99c`. При ошибке показа прогресса LavPulse отменяет задачи анализа и дожидается их завершения перед освобождением пакета работ. Если обработчик отмены тоже завершился ошибкой, приложение сохраняет обе причины.

## Public 1.26.12.7 integration

The normal build restores all three 1.26.12.7 package IDs from NuGet.org. The version activates batched queue notifications automatically. The source and isolated package workflows use the release commit `65da0228c1d076c0377037c9dc0651b5afe881b3` for their comparison builds.

## Подключение опубликованной 1.26.12.7

Штатная сборка восстанавливает все три пакета 1.26.12.7 с NuGet.org. Версия автоматически включает объединение уведомлений при добавлении треков в очередь. Матрицы исходников и изолированных пакетов используют релизный коммит `65da0228c1d076c0377037c9dc0651b5afe881b3` для сравнительных сборок.

## R05/R06 — SET-007

The adaptive settings panel uses the candidate library source. Set `LaveyanaMauiUiSource` to that checkout and pass `EnableSharedAdaptiveSettings=true` to the Windows or Android build. The published 1.26.12.7 build keeps its compatible settings panel while the library changes accumulate.

The candidate places navigation beside the content at a measured width of 500 DIPs or when the workspace supplies a navigation rail. Narrower containers use one expanded section at a time. Both the header and the footer close it. Pending number entries are committed to the draft before a section detaches. At most two detached section views remain cached, with priority for diagnostics. Saving an unchanged draft closes the settings panel without writing preferences.

For R12 verify width transitions, both orientations, increased system text, keyboard activation, repeated selection during animation, footer collapse after scrolling, and a failed section factory. Measure each change through the existing frame and layout traces. The candidate fades opacity on the window frame clock and updates layout once per section change.
