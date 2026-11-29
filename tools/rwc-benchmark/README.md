# RWC dataset benchmark

Temporary research tool; do not merge into master. Requires .NET 10 SDK. No MAUI workload needed by this project.

## Automatic Windows launch

Clone the temporary branch to a separate directory, or download its ZIP from GitHub and extract it. Double-click `Run-RwcBenchmark.cmd` in the repository root. Requires .NET 10 SDK, Windows PowerShell 5.1 and curl.exe. No MAUI workload, Git (for the ZIP option), or Python required.

The launcher builds first, downloads all five archives (~13.4 GB), verifies official MD5 checksums, resumes incomplete downloads when supported by the server, and downloads beat annotations pinned to commit `0a1a6c31dbe73a7f5d44f7caef8cd0999402a4c2`. All downloaded files, scratch files and reports are under the ignored `artifacts/rwc/` directory. Allow additional disk space for diagnostic JSON and ZIP files. Re-running reuses verified archives; the analysis itself starts over. For a lightweight run, use `Run-RwcBenchmark.cmd -Quick` from the command line. If an automatic download fails, retry or place the original verified ZIP in `artifacts/rwc/audio/`.

Send the resulting `artifacts/rwc/reports/RWC_*.zip` for noncommercial research. Full diagnostic reports can be large. Nothing is uploaded automatically.

## Manual launch

1. Download the five RWC ZIPs from https://zenodo.org/records/18656623 into one folder.
2. Clone https://github.com/rwc-music/rwc-annotations separately. Pass its 01_annotations_preprocessed/beats directory (not the repository root).
3. From LavPulse repository root run:

```powershell
dotnet run -c Release --project tools/rwc-benchmark/LavPulse.RwcBenchmark.csproj -- "D:\RWC\audio" "D:\RWC\rwc-annotations\01_annotations_preprocessed\beats" "D:\RWC\reports"
```

Add --quick as the final argument to omit the experimental audit and feature traces. Default mode evaluates the same playback analyzer with diagnostic tracing enabled. The reference is read only after analysis; it never guides inference. The reference BPM is the median inter-beat interval converted to BPM, not a constant-tempo ground truth. Matching uses one-to-one chronological tolerance matching, not mir_eval's complete evaluation suite. Key and structural data are exported but are not scored. Beat 1 annotations are exported separately. Audio is temporarily extracted one file at a time and deleted. No audio is included in the report.

The timestamped report directory and ZIP contain manifest.json and per-track JSON files with reference times, candidate beat positions (48 kHz frames), timing, metrics and diagnostic features. The manifest lists missing archives, failures, unmatched annotations, and coverage. Ctrl+C packages completed tracks; restarting begins a new run. Full diagnostic reports may be large; use --quick for initial testing or split the resulting ZIP by track files if necessary. No automatic uploads. Exit 1 indicates missing/failed audio tracks, not necessarily missing annotations; consult manifest.matched.

Dataset and annotation terms: review the Zenodo record and annotation repository licenses. Annotations CC BY-NC 4.0; attribute Goto et al. (2002/2003) and Balke et al. (2026), DOI 10.5334/tismir.326. Keep research use noncommercial; no audio redistribution. The automatic launcher records the pinned annotation Git commit in the manifest; for manual launches, record it separately.

Compilation and full dataset execution must be verified locally before using results.
