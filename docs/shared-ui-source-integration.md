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
