# Android playback diagnostics

The local ZIP reader verifies the journal manifest, summarizes repeated errors, compares analyzer results, and restores LPTR tables from research reports. [Diagnostic reports and CLI](../../docs/diagnostic-reports.md)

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

## Paired UI audit

Use the same queue, screen mode, and build flags on both revisions. Capture separate traces for 20 manual skips, ten automatic mixes, 20 opens and closes of each overlay type, and at least 30 swipes in both directions. Also capture rotation during a mix, the return from a background playback session, and a 30-minute steady run. At every supported refresh rate test the intended app FPS cap and repeat with a large system text size. Record misses per app surface with the FrameTimeline UI. Use the same target surface and display mode in the comparison. [Perfetto FrameTimeline](https://perfetto.dev/docs/data-sources/frametimeline)

The app trace now identifies `LavPulse.Ui.DeckBind`, `LavPulse.Ui.ActionMenu`, `LavPulse.Ui.DetailAttach`, and `LavPulse.Ui.AdaptiveLayout`. Report their times separately from frame presentation and avoid combining unrelated UI stages into a sum. The detailed system JSON adds `displayCallbacks.callbackIntervals` and `displayCallbacks.managedUiUpdate`. The counters over each frame budget use exact thresholds. Percentiles use 0.25 ms bins, and the overflow bin uses the recorded maximum. Measurements exclude known pauses when the display source restarts. On a panel refresh rate that does not divide the app cap, uneven app update spacing can be intentional. Deadline misses and dropped frames are measured in the platform trace.

Remote or local builds validate packaging and compiler behavior. Use a phone to compare touch arbitration, accessibility focus, thermal drift, and the end-of-transition position in a short landscape window. Retain the package and commit identifiers and compare both the number of frames in the sample and quantile values.

## R04 / AND-002 memory audit

The Android sampler includes Java Heap, Native Heap, Graphics and Private Other from the `dumpsys meminfo` App Summary PSS column. Capture LavPulse's diagnostic journal during the same run for managed live bytes, committed GC bytes, allocation volume and collection counts. These metrics overlap at the process level, so use them as separate time series. Graphics coverage depends on the device's memory accounting. Empty fields mean the device did not report that group.

Use the same library, queue, display mode, cover artwork, output and build on every run. Take an idle baseline and run 20 open/close cycles each for the library and settings and 40 feedback wheel cycles. Alternate selection, cancellation, track change and rotation in the wheel cases. Run the sequences once with playback paused and once with playback and scanning active. Finish with five minutes of foreground idle after the last operation completes. Compare the troughs after each batch, and repeat the same captures with the R04/WIN-003 lifecycle changes. On Windows pair the diagnostic GC metrics with process private bytes, working set and native or GPU memory counters.

## Unexpected Android process exit during a deck transition

With the device connected by ADB, reproduce the exit and collect both the crash buffer and the full log immediately (do not clear the buffers before saving them):

```powershell
adb logcat -b crash -d > LavPulse-crash.txt
adb logcat -b all -d -v threadtime > LavPulse-logcat.txt
adb logcat -d -s LavPulse.Deck > LavPulse-deck.txt
```

The `LavPulse.Deck` tag records incoming deck preparation, binding, animation scheduling/completion and managed callback failures. Native crashes or OS process termination may not appear in the managed debugger; inspect the full log for fatal signals, AndroidRuntime, tombstones, ANR or low-memory process kills. Logs can contain unrelated app/device information; review and redact before sharing. A successful transition in the log is not proof of successful audio output or GPU presentation.

## Unexpected Windows process exit during a deck transition

In Settings → Diagnostics, export Interface, Audio and Errors around the time of the failure. Research mode records the first waveform and cursor draw milestones. Managed exception records contain the exception type and HRESULT. The continuous journal is separate from the bounded legacy Windows failure log and opt-in EventSource described below. A native fail-fast may terminate before the current batch is stored.

Windows persists managed failures to `%LOCALAPPDATA%\LavPulse\Diagnostics\playback-ui.log` with one rotated file. New files are limited to 512 KiB each. Unhandled WinUI and AppDomain exceptions are observed without setting `Handled`. Native fail-fast can bypass managed handlers.

Startup, deck and artwork binding, and first waveform/cursor draws are emitted through the opt-in `LavPulse-PlaybackUI` event provider. Normal transition events perform no file writes inside LavPulse. Start the collector before changing tracks and stop it after the incident.

```powershell
dotnet-trace collect --process-id (Get-Process Laveyana.LavPulse).Id --providers "LavPulse-PlaybackUI:0:4" -o lavpulse-deck.nettrace
```

Immediately after reproducing the exit, collect the Windows Application event log and the failure log.

```powershell
Get-WinEvent -FilterHashtable @{LogName='Application';Id=1000,1001,1026;StartTime=(Get-Date).AddMinutes(-15)} -ErrorAction SilentlyContinue | Format-List TimeCreated,Id,ProviderName,Message
Get-Content "$env:LOCALAPPDATA\LavPulse\Diagnostics\playback-ui.log" -Tail 100
```

For `0xC000027B`, capture a per-executable WER dump with the app detached from Visual Studio. Open it in WinDbg with system symbols and the exact application PDBs. Examine the original HRESULT and stowed or nested stack alongside the faulting module. [WER LocalDumps](https://learn.microsoft.com/en-us/windows/win32/wer/collecting-user-mode-dumps)

## Сбой Windows при смене деки

Обычные события перехода доступны в `LavPulse-PlaybackUI` по команде выше. Файл `playback-ui.log` сохраняет критические управляемые исключения и имеет одну копию ротации. Приложение не помечает неизвестное исключение обработанным. При нативном завершении снимите локальный WER-дамп и извлеките начальный HRESULT и стек. Настройки, медиатека и кэш остаются пригодными для повторного прогона.
