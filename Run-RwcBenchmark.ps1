[CmdletBinding()]
param(
    [switch]$Quick,
    [ValidateSet('Summary', 'Standard', 'Full')][string]$Report,
    [switch]$ClipReferenceTail,
    [string]$Resume
)

if ($Quick -and $Report) { throw '-Quick and -Report cannot be combined.' }

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = $PSScriptRoot
$work = Join-Path $root 'artifacts\rwc'
$audio = Join-Path $work 'audio'
$reports = Join-Path $work 'reports'
$scratch = Join-Path $work 'temp'
$annotationCommit = '0a1a6c31dbe73a7f5d44f7caef8cd0999402a4c2'
$annotationFolder = Join-Path $work "rwc-annotations-$annotationCommit"
$beats = Join-Path $annotationFolder '01_annotations_preprocessed\beats'
$project = Join-Path $root 'tools\rwc-benchmark\LavPulse.RwcBenchmark.csproj'
$files = [ordered]@{
    'RWC-C.zip' = '2ac9139c4f03a65885ae0d0d299f67f8'
    'RWC-G.zip' = 'e78cddfb6fa639bcb6a61ad873f3cceb'
    'RWC-J.zip' = 'c5d7d989e1afb8257ec50a3696d90c37'
    'RWC-P.zip' = '960a11a2d7fb603ad0dae8428f53d4f0'
    'RWC-R.zip' = '63e3b6263656a42c592ce1e90a88caa3'
}

function Test-Hash([string]$Path, [string]$Expected) {
    return ((Test-Path -LiteralPath $Path -PathType Leaf) -and
        ((Get-FileHash -LiteralPath $Path -Algorithm MD5).Hash -eq $Expected))
}

function Download([string]$Url, [string]$Destination, [switch]$Resume) {
    $curlArgs = @('--fail', '--location', '--retry', '3', '--retry-delay', '5',
        '--connect-timeout', '30', '--progress-bar', '--output', $Destination)
    if ($Resume -and (Test-Path -LiteralPath $Destination)) { $curlArgs += @('--continue-at', '-') }
    & curl.exe @curlArgs $Url
    $code = $LASTEXITCODE
    if ($code -eq 33 -and $Resume) {
        Write-Host 'Server refused range requests; restarting this file.'
        Remove-Item -LiteralPath $Destination -Force
        & curl.exe --fail --location --retry 3 --connect-timeout 30 --progress-bar --output $Destination $Url
        $code = $LASTEXITCODE
    }
    if ($code -ne 0) { throw "Download failed (curl exit $code): $Url. Run again to retry." }
}

$lock = $null
$exitCode = 1
try {
    Get-Command dotnet -ErrorAction Stop | Out-Null
    Get-Command curl.exe -ErrorAction Stop | Out-Null
    $sdk = & dotnet --list-sdks
    if ($LASTEXITCODE -ne 0 -or -not ($sdk -match '^10\.')) {
        throw 'Install the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0'
    }
    New-Item -ItemType Directory -Force -Path $work, $audio, $reports, $scratch | Out-Null
    $lock = [IO.File]::Open((Join-Path $work 'run.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    Push-Location -LiteralPath $root
    try {
        Write-Host '[1/4] Restoring and building benchmark (Release)...'
        & dotnet build $project -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Build failed; no new dataset downloads were started.' }

        Write-Host '[2/4] Downloading/verifying RWC archives (~13.4 GB total)...'
        foreach ($name in $files.Keys) {
            $destination = Join-Path $audio $name
            $partial = "$destination.part"
            Write-Host "Checking $name"
            if (Test-Hash $destination $files[$name]) { Write-Host 'Already verified.'; continue }
            if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Force }
            if (-not (Test-Hash $partial $files[$name])) {
                $url = "https://zenodo.org/records/18656623/files/$($name)?download=1"
                Download $url $partial -Resume
                if (-not (Test-Hash $partial $files[$name])) {
                    Remove-Item -LiteralPath $partial -Force
                    throw "MD5 mismatch for $name. Run again to download a fresh copy."
                }
            }
            Move-Item -LiteralPath $partial -Destination $destination
            Write-Host "Verified $name"
        }

        Write-Host '[3/4] Preparing pinned reference beat annotations...'
        $marker = Join-Path $annotationFolder '.lavpulse-complete'
        if (-not ((Test-Path -LiteralPath $marker) -and (Test-Path -LiteralPath $beats))) {
            $archive = Join-Path $work "annotations-$annotationCommit.zip"
            $stage = Join-Path $work 'annotations-staging'
            if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
            if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
            Download "https://codeload.github.com/rwc-music/rwc-annotations/zip/$annotationCommit" $archive
            Expand-Archive -LiteralPath $archive -DestinationPath $stage -Force
            $source = Join-Path $stage "rwc-annotations-$annotationCommit"
            $sourceBeats = Join-Path $source '01_annotations_preprocessed\beats'
            if (-not (Test-Path -LiteralPath $sourceBeats)) { throw 'Unexpected annotation ZIP layout.' }
            if (Test-Path -LiteralPath $annotationFolder) { Remove-Item -LiteralPath $annotationFolder -Recurse -Force }
            Move-Item -LiteralPath $source -Destination $annotationFolder
            Set-Content -LiteralPath $marker -Value $annotationCommit -Encoding Ascii
            Remove-Item -LiteralPath $stage -Recurse -Force
            Remove-Item -LiteralPath $archive -Force
        }
        $count = @(Get-ChildItem -LiteralPath $beats -Recurse -File -Filter 'RWC_*.csv').Count
        if ($count -eq 0) { throw 'No reference beat files found.' }
        Write-Host "Reference beat files: $count"

        Write-Host '[4/4] Running LavPulse analyzer...'
        $env:LAVPULSE_RWC_ANNOTATION_COMMIT = $annotationCommit
        $env:TEMP = $scratch
        $env:TMP = $scratch
        $metadata = Join-Path $annotationFolder 'metadata.csv'
        $runArgs = @('run', '--no-build', '-c', 'Release', '--project', $project, '--', $audio, $beats, $reports,
            '--metadata', $metadata)
        if ($Quick) { $runArgs += '--quick' }
        if ($Report) { $runArgs += @('--report', $Report) }
        if ($ClipReferenceTail) { $runArgs += '--clip-reference-tail' }
        if ($Resume) { $runArgs += @('--resume', $Resume) }
        & dotnet @runArgs
        $exitCode = $LASTEXITCODE
        Write-Host "Reports: $reports"
        if ($exitCode -ne 0) { Write-Warning "Benchmark exited with code $exitCode. Check manifest.json and console output." }
    }
    finally { Pop-Location }
}
catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    $exitCode = 1
}
finally {
    if ($null -ne $lock) { $lock.Dispose() }
}
exit $exitCode
