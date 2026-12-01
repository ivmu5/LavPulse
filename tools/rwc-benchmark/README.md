# RWC dataset benchmark

Temporary research tool; do not merge into master. Requires .NET 10 SDK. No MAUI workload needed by this project.

## Automatic Windows launch

Clone the temporary branch to a separate directory, or download its ZIP from GitHub and extract it. Double-click `Run-RwcBenchmark.cmd` in the repository root. Requires .NET 10 SDK, Windows PowerShell 5.1 and curl.exe. No MAUI workload, Git (for the ZIP option), or Python required.

The launcher builds first, downloads all five archives (~13.4 GB), verifies official MD5 checksums, resumes incomplete downloads when supported by the server, and downloads beat annotations pinned to commit `0a1a6c31dbe73a7f5d44f7caef8cd0999402a4c2`. All downloaded files, scratch files and reports are under the ignored `artifacts/rwc/` directory. Allow additional disk space for diagnostic JSON and ZIP files. Use `Run-RwcBenchmark.cmd -Report Standard -Resume RWC_standard` to keep completed analyses across runs. For a lightweight run, use `Run-RwcBenchmark.cmd -Quick`. If an automatic download fails, retry or place the original verified ZIP in `artifacts/rwc/audio/`.

Send the resulting `artifacts/rwc/reports/RWC_*.zip` for noncommercial research. Full diagnostic reports can be large. Nothing is uploaded automatically.

## Manual launch

1. Download the five RWC ZIPs from https://zenodo.org/records/18656623 into one folder.
2. Clone https://github.com/rwc-music/rwc-annotations separately. Pass its 01_annotations_preprocessed/beats directory (not the repository root).
3. From LavPulse repository root run:

```powershell
dotnet run -c Release --project tools/rwc-benchmark/LavPulse.RwcBenchmark.csproj -- "D:\RWC\audio" "D:\RWC\rwc-annotations\01_annotations_preprocessed\beats" "D:\RWC\reports"
```

Add --quick as the final argument to omit the experimental audit and feature traces. Default mode evaluates the same playback analyzer with diagnostic tracing enabled. The reference is read only after analysis; it never guides inference. The reference BPM is the median inter-beat interval converted to BPM, not a constant-tempo ground truth. Matching uses one-to-one chronological tolerance matching, not mir_eval's complete evaluation suite. Key and structural data are exported but are not scored. Beat 1 annotations are exported separately. Audio is temporarily extracted one file at a time and deleted. No audio is included in the report.

The report directory and ZIP contain `manifest.json` and per-track JSON files with reference times, candidate beat positions (48 kHz frames), timing, metrics and diagnostic features. The manifest lists missing archives, failures, unmatched annotations, and coverage. Ctrl+C packages completed tracks. Without a resume name each invocation starts in a new timestamped directory. Full diagnostic reports may be large. Use `--quick` for initial testing or split the resulting ZIP by track files if necessary. Exit 1 indicates missing or failed audio tracks. Consult `manifest.matched` for annotation coverage.

Dataset and annotation terms: review the Zenodo record and annotation repository licenses. Annotations CC BY-NC 4.0; attribute Goto et al. (2002/2003) and Balke et al. (2026), DOI 10.5334/tismir.326. Keep research use noncommercial; no audio redistribution. The automatic launcher records the pinned annotation Git commit in the manifest; for manual launches, record it separately.

Compilation and full dataset execution must be verified locally before using results.

## Report and reference modes

`--report summary` writes a manifest with track scores and collection aggregates only. `--report standard` additionally keeps reference, candidate and downbeat positions, local sections, confidence and timing. `--report full` is the default and includes diagnostic feature traces. The three modes score the same available candidates. The compatibility option `--quick` analyzes without the audit path. Each completed manifest includes an aggregate at 20, 30, 50, 70, 100 and 180 ms. A path absent on a scored recording contributes zero predictions to aggregate recall and F1.

The dataset inventory distinguishes 315 works and 328 recordings. Supply `--metadata <metadata.csv>` to check recording identities using the file from the pinned annotation revision. The PowerShell launcher supplies it. Its equivalent switches are `-Report Summary|Standard|Full` and `-ClipReferenceTail`.

Strict evaluation retains the historical rule, including its 100 ms allowance past physical duration. `--clip-reference-tail` scores the ordered reference prefix before the end of PCM and records original and removed counts. It rejects a clipped prefix shorter than two marks and still requires finite, nonnegative, ascending annotations. Keep this result separate from strict comparisons. Audio completion and reference coverage have separate counts.

`--self-test` checks the inventory, reference domains and aggregate denominators. Run `python tools/rwc-benchmark/test_report_modes.py dotnet path/to/Laveyana.Audio.Playback.Checks.dll` to exercise all export modes on 328 short synthetic WAVs.

## Resume an analysis

Append `--resume RWC_standard --report standard` to the manual invocation. Repeat the same name and options after interruption. The process keeps one `active.wav` and completion records under `.checkpoint`. It verifies each archive SHA-256 once per run and checks the annotation bytes and saved outputs for each recording. Changed source archives invalidate their collection. A changed annotation or damaged detail invalidates its recording. Use a new name after changing the report mode, reference domain, verified recording inventory, analyzer build or runtime. Keep the inputs stable while the collector is running.

The manifest reports `resumedRecordings` and `analyzedRecordings`. Reused `analysisMs` values refer to the original measurements. The collector rebuilds aggregate scores and packages a complete set of currently verified outputs, then replaces the ZIP. Keep the run directory to resume and share the ZIP for further analysis. The ZIP includes only the manifest and declared details.

Run `python tools/rwc-benchmark/test_resume.py dotnet path/to/Laveyana.Audio.Playback.Checks.dll` to compare clean and resumed reports and exercise abrupt termination, changed annotations, archive changes and damaged checkpoints. On Unix it also verifies Ctrl+C via SIGINT.

Run `python tools/rwc-benchmark/test_python_pipeline.py dotnet path/to/Laveyana.Audio.Playback.Checks.dll` in the research Python environment. The test stops a native Full run mid-corpus, resumes it, splits the ZIP, derives Standard and Summary, creates NPZ snapshots and replays beat counts. It compares all 328 fresh and resumed recordings, including previously completed click-track inputs with nonempty grid matches. The collector stays in this research branch.

## Краткая инструкция

`-Report Summary` сохраняет сводку и оценки записей. `-Report Standard` добавляет сетки, разметку, участки и время анализа. `-Report Full` сохраняет все диагностические трассы. Ветки анализа и метрики у этих трёх режимов одинаковы.

По умолчанию действует прежняя методика проверки разметки. `-ClipReferenceTail` запускает отдельную оценку по отметкам внутри длительности PCM. В манифесте записаны режим, число обрезанных отметок, 315 произведений, 328 ожидаемых записей и число записей с пригодной разметкой.

Для возобновления используйте `Run-RwcBenchmark.cmd -Report Standard -Resume RWC_standard`. При повторном запуске укажите то же имя и параметры. Сборщик проверит SHA-256 архивов, разметки и сохранённых результатов. Изменение разметки ведёт к пересчёту одной записи, изменение исходного архива — его коллекции. После смены сборки анализатора, режима или домена разметки задайте новое имя. В `manifest.json` указано, сколько записей восстановлено и сколько обработано заново. Для возобновления сохраните папку прогона. Для передачи достаточно итогового ZIP.

Сквозной тест `test_python_pipeline.py` прерывает полный прогон, возобновляет его, обрабатывает две ZIP-части и сравнивает счётчики долей по готовым NPZ. Он проверяет прогоны с числовыми именами и именами по идентификатору записи.
