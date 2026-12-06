# Using the shared UI

Normal builds use the published Laveyana.Maui.UI 1.26.12.1 packages on all supported targets. The core, Windows and Android package versions are pinned together in [SharedUi.props](../SharedUi.props), imported by MauiPlatforms.props and the portable regression checks. No local library checkout is required.

The shared path includes notifications, HSV picker, display clock, Android frame callback, adaptive layout, list/tree geometry, swipe math, popup placement, marquee and contrast. The adapters retain LavPulse's theme, musical models, gestures and window insets.

To develop against an unreleased library checkout, pass an absolute path:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
```

The temporary compatibility path can still be selected explicitly with `-p:UseSharedLaveyanaUi=false`. Remove it only after native visual and lifecycle parity has been verified. Playback and DSP projects remain independent of MAUI.

## Совместная проверка

Штатная сборка и переносимые регрессионные проверки используют опубликованный пакет 1.26.12.1. Общая версия закреплена в SharedUi.props. Для разработки неопубликованных API можно указать абсолютный путь LaveyanaMauiUiSource. Новые общие компоненты включены по умолчанию; временный резервный путь доступен через UseSharedLaveyanaUi=false до проверки на устройствах. Музыкальные модели, DSP и транспорт остаются в LavPulse.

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
