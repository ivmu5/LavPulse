# Using the shared UI

Normal builds use the published Laveyana.Maui.UI 0.26.11.4 packages on all supported targets. The core, Windows and Android package versions are pinned together in [SharedUi.props](../SharedUi.props), imported by MauiPlatforms.props and the portable regression checks. No local library checkout is required.

The shared path includes notifications, HSV picker, display clock, Android frame callback, adaptive layout, list/tree geometry, swipe math, popup placement, marquee and contrast. The adapters retain LavPulse's theme, musical models, gestures and window insets.

To develop against an unreleased library checkout, pass an absolute path:

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
```

The temporary compatibility path can still be selected explicitly with `-p:UseSharedLaveyanaUi=false`. Remove it only after native visual and lifecycle parity has been verified. Playback and DSP projects remain independent of MAUI.

## Совместная проверка

Штатная сборка и переносимые регрессионные проверки используют опубликованный пакет 0.26.11.4. Общая версия закреплена в SharedUi.props. Для разработки неопубликованных API можно указать абсолютный путь LaveyanaMauiUiSource. Новые общие компоненты включены по умолчанию; временный резервный путь доступен через UseSharedLaveyanaUi=false до проверки на устройствах. Музыкальные модели, DSP и транспорт остаются в LavPulse.
