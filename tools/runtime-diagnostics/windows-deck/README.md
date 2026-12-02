# WinUI deck handoff experiment

Run the cases on one Windows machine with one SDK, display mode, playback profile and input order. The failing revision after #226 is the positive control. A passing candidate remains inconclusive when that revision also passes on the machine. The automated replay attaches the real `PlayerView` to WinUI, supplies two synthetic waveforms and a synthetic spectrum, and verifies a native second deck becomes visible before committing each handoff. It records display callback intervals and `LayoutUpdated` signals. Audio devices, codecs, the live queue, actual frame presentation and album-art decoding require the separate full-player pass below.

| Case | Base | Overview and exit Clip | Deck entrance/exit commit | Other changes |
|---|---|---|---|---|
| `pre220` | `6f8f374` | Older deck layout | In rendering callback | Artwork preparation omitted in the fixture |
| `introduced` | `d3fc903` | Enabled | In rendering callback | Artwork preparation omitted in the fixture |
| `pre226` | `5880356` | Enabled | In rendering callback | Before #226 |
| `baseline` | `ce87cd9` | Enabled | In rendering callback | #226 |
| `A` | `71a4a14` | Disabled | In rendering callback | #226 |
| `B` | `98524f3` | Enabled | Enqueued | #226 |
| `C` | B plus the patch from A | Disabled | Enqueued | #226 |
| `D` | `ce87cd9` plus draw guards | Enabled | In rendering callback | No first-draw tracing |
| `E` | `5f80048` | Disabled | Enqueued | Full #227 |
| `master` | `5f80048` by default | As in pinned revision | As in pinned revision | Use `--master-revision` for a newer commit |
| `A-overview` | `ce87cd9` plus one part of A | Overview disabled | In rendering callback | #226 |
| `A-exit` | `ce87cd9` plus one part of A | Exit disabled | In rendering callback | #226 |

B defers the structural entrance and exit commits. The overview's own visibility can still change in `AdvanceOverview`. C versus B toggles Clip with dispatch held fixed. C versus A toggles dispatch with Clip held fixed. If a surviving variant is confirmed on Windows, repeat its paired failing control in reverse order. A-versus-baseline and B-versus-baseline provide the other two comparisons. Record each process exit, the native signature and the number of attempted and completed switches.

## Run

Use the full repository history, .NET SDK 10.0.400, the `maui-windows` workload and Git. The script creates an isolated worktree. An output directory must be new. It writes JSON and the variant patch under `results/`. With the automatic replay, it skips the application's production file association setup and uses a separate instance key. Close another running copy of the experiment before starting a new one.

```powershell
git fetch origin master research/winui-crash-clip-only research/winui-crash-dispatch-only
dotnet --version
dotnet workload install maui-windows
python tools/runtime-diagnostics/windows-deck/windows_deck_experiment.py --case baseline --configuration Debug --output "$env:TEMP/lp-baseline-debug" --turns 100
python tools/runtime-diagnostics/windows-deck/windows_deck_experiment.py --case A --configuration Debug --output "$env:TEMP/lp-a-debug" --turns 100
```

`completed` requires the process to finish and the native deck visibility checks to complete all requested transitions. `stowed_exception` reports the process exit code. Compare the enclosed HRESULT and originating stack before correlating it with a particular WER bucket. `incomplete`, `timeout` and `probe_error` provide no negative evidence for the crash. The runner's logical cap is adjustable with `--fps 30`, `--fps 60` or `--fps 120`. Its callback timing does not measure rendered FPS or DWM presentation. `--prepare-only` checks the same patch application on Linux.

Run the unchanged application with the same variants by adding `--manual-build`. This writes a normal `.exe` to `app/`. Use a separate Windows profile if possible. Test a fixed local queue with overview enabled and an audio mix long enough for both deck animations. Begin with baseline → A → baseline and baseline → B → baseline. If only C passes, try C → A → C and C → B → C. Run at least 100 successful switches per surviving configuration in Debug and Release. Record manual and automatic switches, short mixes, resize, overlay, fullscreen, minimize/restore, and the same 60/120 FPS settings. Pair elapsed/UI-thread results using WPR or another native trace on the same display. Preserve the existing library and caches.

## Preserve the originating error

On the reproducing machine run the original executable detached from Visual Studio. Set per-executable WER LocalDumps for `Laveyana.LavPulse.exe` with `DumpType=2` and a small `DumpCount`. Use the default `%LOCALAPPDATA%\CrashDumps` directory or your own directory. Administrative rights are required. If the per-app key already exists, preserve its settings and use the current configuration or restore its prior values after the test. [Microsoft LocalDumps instructions](https://learn.microsoft.com/en-us/windows/win32/wer/collecting-user-mode-dumps)

The follow-up CI captures a dump from the synthetic baseline on its isolated runner. Only HRESULTs and module-relative stack offsets are exported. `read_stowed_dump.py` can read an equivalent x64 dump locally when its captured memory is sufficient.

Open the dump with WinDbg and keep symbols for the exact application build. The Microsoft symbol server covers the system and available Windows components. Start with `.symfix`, `.reload`, `!analyze -v`, `.exr -1`, `.ecxr`, and `k`. For `0xC000027B`, the two parameters identify the array of stowed records and its count. Read the stored `ResultCode`, originate stack and nested WinRT/CLR exception for each record. Record the first application or MAUI interop call, thread and stage. The last `Microsoft.UI.Xaml.dll` frame is the termination site. Full dumps can contain application data. Retain them locally and share the reduced stack and HRESULT for a public issue. [Microsoft stowed exception format](https://learn.microsoft.com/en-us/windows/win32/wer/stowed-exception-information-v2)

## По-русски

Сначала проверьте, что `baseline` воспроизводит исходный вылет на этой машине. Сопоставьте в нативном дампе внутренний HRESULT и исходный стек. Затем попарно сравните A, B и C с повторным включением подозреваемого механизма. В A можно проверить обрезание обзорной волны и уходящей деки отдельно. Один успешный прогон без воспроизводящегося контроля остаётся недостаточным для отката защит. `--manual-build` собирает обычное приложение для проверки реальной очереди, обложек, звука, разных настроек и восстановления из фона. Автоматический сценарий проверяет путь WinUI с синтетическими входными данными и записывает интервалы кадрового источника.
