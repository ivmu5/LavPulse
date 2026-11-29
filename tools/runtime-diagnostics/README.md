# Android playback diagnostics

Use an Android 12 or later device for native FrameTimeline. The standard APK and a build with trace markers can be measured with the same procedure. For application markers, build the Android project with its normal dependencies and the opt-in property.

```sh
dotnet build samples/LavPulse/LavPulse.Android.csproj -c Release -p:LavPulsePerfTrace=true
python3 tools/runtime-diagnostics/sample_android.py lavpulse-60min-run.csv --minutes 60
adb shell perfetto --txt -c - -o /data/misc/perfetto-traces/lavpulse.perfetto-trace < tools/runtime-diagnostics/android-perfetto.pbtx
adb pull /data/misc/perfetto-traces/lavpulse.perfetto-trace ./lavpulse.perfetto-trace
```

Use the installed build with a repeatable audio queue and keep the refresh setting fixed during each comparison. Take a 20 s Perfetto capture near the beginning and at the first visible slowdown, before opening another panel. Capture again after returning to the player. Repeat for idle playback and playback during analysis and export, and at 60, 90 and 120 Hz where available. Use the 10, 30, 60 and 120 minute CSV runs to track memory and app rendering costs. Record phase changes separately, including orientation, queue editor, library, background, screen off, and resume. The CSV's frame rows are recent gfxinfo samples. They do not represent all frames since the preceding sample. App completion duration and system presentation are separate clocks.

Trace sections are prefixed with `LavPulse.`. Count display ticks and accepted updates separately. Compare spectrum invalidation, spectrum draws, waveform draws, queue spectrum draws, and frame loop start/stop markers. Compare audio rendering with blocking AudioTrack writes and the scheduler trace. `LavPulse.AudioTrack.Underruns` samples the cumulative application-level write-buffer underrun count about once per audio second and may reset on a new AudioTrack instance. This counter has a different scope from 21.33 ms managed render time and from PCM prefetch starvation. Use FrameTimeline for deadline misses and displayed frames.

The app markers are compiled out of normal builds. Measure instrumentation cost by comparing the same 20 s interval on the trace build with and without app tracing. For managed allocations and GC, run a separate .NET profiling session when supported and correlate against the playback timeline. Raw Perfetto traces can contain system-wide scheduling and process information. Share the CSV or reviewed timing summaries when those are sufficient. Inputs, track names and audio are excluded from the app marker strings and sample CSV.

## Диагностика Android

Сборка с `-p:LavPulsePerfTrace=true` добавляет временные метки рендера, записи AudioTrack, Choreographer и основных графических компонентов. Проведите прогоны на одном устройстве с одинаковыми очередью и настройкой экрана. Запишите 20 секунд в начале, при первом замедлении до смены панели и после возврата. Сравните воспроизведение без нагрузки и при анализе с экспортом. Повторите при 60, 90 и 120 Гц на поддерживаемом экране. Сделайте выборки на 10, 30, 60 и 120 минут и пометьте моменты поворота, входа в медиатеку и очередь, отключения экрана и возобновления.

CSV хранит агрегаты недавних приложенческих кадров по `gfxinfo` и PSS/RSS. Для системной презентации используйте FrameTimeline. Отдельно сопоставьте превышения бюджета рендера, длительность блокирующей записи AudioTrack и накопительный счётчик AudioTrack. При передаче данных проверьте содержимое системной трассы. Агрегированный CSV не содержит путей и названий музыкальных файлов.

Use `summary.sql` in the local Perfetto SQL interface to compare section counts and p50, p95, p99 and p99.9. At short capture durations p99.9 may be the maximum. Managed render deadlines depend on the playback configuration and should be interpreted alongside the underrun counter.
