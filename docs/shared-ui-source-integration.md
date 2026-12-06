# Using the shared UI

Normal builds use the published Laveyana.Maui.UI 0.26.11.5 packages on all supported targets. The core, Windows and Android package versions are pinned together in [SharedUi.props](../SharedUi.props), imported by MauiPlatforms.props and the portable regression checks. No local library checkout is required.

The shared path includes notifications, HSV picker, display clock, Android frame callback, adaptive layout, list/tree geometry, swipe math, popup placement, marquee and contrast. The adapters retain LavPulse's theme, musical models, gestures and window insets.

To develop against an unreleased library checkout, pass an absolute path:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
```

The temporary compatibility path can still be selected explicitly with `-p:UseSharedLaveyanaUi=false`. Remove it only after native visual and lifecycle parity has been verified. Playback and DSP projects remain independent of MAUI.

## Совместная проверка

Штатная сборка и переносимые регрессионные проверки используют опубликованный пакет 0.26.11.5. Общая версия закреплена в SharedUi.props. Для разработки неопубликованных API можно указать абсолютный путь LaveyanaMauiUiSource. Новые общие компоненты включены по умолчанию; временный резервный путь доступен через UseSharedLaveyanaUi=false до проверки на устройствах. Музыкальные модели, DSP и транспорт остаются в LavPulse.

## Five-zone workspace and split notification flow

Requires the UI library 0.26.12.3 (or the source from ivmu5/Laveyana.Maui.UI#19). Until the three NuGet packages are published, the default package pin stays at 0.26.12.2. The new mode is automatically enabled for the coordinated 0.26.12.3 pin. For an explicit source build:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI -p:EnableFiveZoneWorkspace=true
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI -p:EnableFiveZoneWorkspace=true
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI -p:EnableFiveZoneWorkspace=true
````

The five-zone source workflow checks the exact library PR revision, separately from the released-package builds. After publication, update the package pin and remove the temporary source workflow. Verify real-device overlay motion, resizing during animation, background completion, dismissal and focus/scroll preservation before treating the visual implementation as complete.
## V1 preview

The five-zone source workflow checks the pinned V1 candidate for Windows, Android and the portable playback suite. For a local preview, add `-p:EnableV1Ui=true` to a source build.

```bash
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:EnableV1Ui=true -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:EnableV1Ui=true -p:EnableFiveZoneWorkspace=true -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
```

In the preview, queue and library analysis, media copies and archive creation use one application resource budget. The driver consumes the existing PCM and applies the same live transport commands. The workspace owns its own theme and input targets. Simple dropdowns such as the deck actions use the workspace overlay host. Queue views read an observable presentation snapshot while the player library supplies track identity.

On Windows and Android, play music continuously while running a library analysis, importing media and creating an archive. Compare underruns, frame times and memory with the default build. Verify that native Back closes a shared menu, system file activation still queues media, and returning from a background window restores the correct track and action state.
