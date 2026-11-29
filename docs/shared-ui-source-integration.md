# Using the shared UI changes

This change depends on the matching Laveyana.Maui.UI feature branch. Use an absolute path to a checkout of that repository to test the shared Controls, Android and Windows packages together. Normal restore still uses the published 0.26.11.3 packages.

```sh
dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
dotnet build samples/LavPulse/LavPulse.csproj -c Release -p:LaveyanaMauiUiSource=/path/to/Laveyana.Maui.UI
```

The source mode takes the shared notification host, adaptive layout, tree and list geometry, swipe and menu placement, frame cadence, Android frame callback, marquee, color contrast, and HSV picker. The app adapters supply the existing label factories, palette, WinUI header inset and pointer routing. Ordinary numeric normalization uses the previously published `UiNumberRange`.

Review the library change first. After the shared packages are available at a coordinated version, use `-p:UseSharedLaveyanaUi=true -p:LaveyanaMauiUiVersion=<published-version>` to test the package path. Then make that verified version the application default and remove the temporary 0.26.11.3 compatibility branches.

## Совместная проверка

Параметр `LaveyanaMauiUiSource` указывает на локальную копию ветки общей библиотеки и включает новые реализации. Обычная сборка использует опубликованный пакет 0.26.11.3. Музыкальная очередь, медиатека, BeatGrid, мастер-спектр и сценарии приложения продолжают принадлежать LavPulse. Адаптер уведомлений сохраняет тему, кнопки действий, русские подписи и привязку к окну.

Сначала проверяется библиотека. После отдельно выполненной публикации согласованной версии проверяется пакетная сборка потребителя. Затем меняется штатная версия и убирается временный совместимый код.
