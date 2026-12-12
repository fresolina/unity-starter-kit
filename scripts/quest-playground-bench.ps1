# Measures Playground and Playground 2 on a connected Quest with their bench
# (project-demo/Assets/Demo/Scripts/PlaygroundBench.cs): a fixed view from the spawn point and one up at the sky, in
# several rendering settings. The two scenes are run in turn, -Runs times each, so that they share the headset's
# temperature. Prints the headset's own GPU time and frame rate per scene, view and case. The demo must be installed:
# run scripts\quest-smoke.ps1 first. The headset has to be awake and unlocked, worn or kept awake, for the whole run
# (about 3 minutes a run).
#
#   scripts\quest-playground-bench.ps1
#   scripts\quest-playground-bench.ps1 -Runs 1 -Bench playgroundShadowBench
#   scripts\quest-playground-bench.ps1 -Bench playgroundCandleBench    # Playground 2 only: its candle's light, shadows and bounce
#   scripts\quest-playground-bench.ps1 -Bench playgroundProbeBench     # Playground 2 only: capturing its reflection probes
#   scripts\quest-playground-bench.ps1 -Bench playgroundCostBench      # Playground 2 only: what the pipeline asset's shadow and light layer support cost

param(
    [int]$Runs = 2,
    [ValidateSet('playgroundBench', 'playgroundScaleBench', 'playgroundShadowBench', 'playgroundCandleBench', 'playgroundProbeBench', 'playgroundCostBench')]
    [string]$Bench = 'playgroundBench',
    # As in the demo catalogue, with underscores for spaces.
    [string[]]$Scenes = @('Playground', 'Playground_2_(baked_GI)'),
    [int]$TimeoutMinutes = 8
)

$ErrorActionPreference = 'Stop'
if ($Bench -in 'playgroundCandleBench', 'playgroundProbeBench', 'playgroundCostBench' -and -not $PSBoundParameters.ContainsKey('Scenes')) { $Scenes = @('Playground_2_(baked_GI)') }
$package = 'com.acurati.demo'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\project-demo')).Path
$results = Join-Path $project "Builds\Quest\$Bench"

$adb = (Get-Command adb -ErrorAction SilentlyContinue).Source
if (-not $adb) {
    $adb = @($env:ProgramW6432, $env:ProgramFiles) | Where-Object { $_ } | ForEach-Object {
        Join-Path $_ 'Meta VR Developer Hub\resources\bin\adb.exe'
        Join-Path $_ 'Meta Quest Developer Hub\resources\bin\adb.exe'
    } | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $adb) { throw 'adb was not found.' }
$serial = $null
foreach ($line in (& $adb devices)) {
    if ($line -notmatch '^(\S+)\s+device$') { continue }
    $candidate = $Matches[1]
    if ((& $adb -s $candidate shell getprop ro.product.model | Out-String) -match 'Quest') { $serial = $candidate; break }
}
if (-not $serial) { throw 'No headset is connected.' }

function Assert-Unlocked {
    & $adb -s $serial shell input keyevent KEYCODE_WAKEUP
    Start-Sleep -Seconds 2
    if ((& $adb -s $serial shell dumpsys deviceidle | Out-String) -match 'mScreenLocked=true') {
        throw 'The headset shows its lock screen. Put it on, unlock it, and run this again.'
    }
}

function Get-Median($list) {
    if ($list.Count -eq 0) { return [double]::NaN }
    $sorted = @($list | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

if (Test-Path $results) { Remove-Item -LiteralPath $results -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force $results | Out-Null
$activity = (& $adb -s $serial shell cmd package resolve-activity --brief $package | Select-Object -Last 1).Trim()
if ($activity -notmatch '/') { throw 'The demo is not installed.' }

$invariant = [Globalization.CultureInfo]::InvariantCulture
$times = [ordered]@{}
$rates = @{}
$levels = @{}
$stale = @{}
$captures = @{}
$errors = 0
for ($run = 1; $run -le $Runs; $run++) {
    foreach ($scene in $Scenes) {
        $name = $scene -replace '[^\w]+', '-'
        $log = Join-Path $results "$name-$run.log"
        Assert-Unlocked
        & $adb -s $serial shell am force-stop $package
        & $adb -s $serial logcat -c
        $recorder = Start-Process $adb -ArgumentList "-s $serial logcat" -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
        $done = $false
        try {
            # The inner quotes are for the device's shell: the arguments reach Unity as one string extra.
            & $adb -s $serial shell "am start -n '$activity' -e unity '-demoScene $scene -$Bench'" | Out-Null
            Write-Host "Run $run, $scene"
            $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
            $shot = $false
            while (-not $done -and (Get-Date) -lt $deadline) {
                Start-Sleep -Seconds 1
                $lines = @(Get-Content $log -Tail 4000 -ErrorAction SilentlyContinue | Select-String -SimpleMatch '[PlaygroundBench]')
                $done = [bool]($lines | Select-String -SimpleMatch '[PlaygroundBench] Done')
                if ($lines | Select-String -SimpleMatch '[PlaygroundBench] Timed out') { break }
                # One picture of each view of the first run: a wrong picture is measured as willingly as a right one.
                $last = $lines | Select-Object -Last 1
                if ($run -eq 1 -and $last -and $last.Line -match 'begin 0 (\w+) ' -and $shot -ne $Matches[1]) {
                    $shot = $Matches[1]
                    & $adb -s $serial shell screencap -p /sdcard/playground-bench.png
                    & $adb -s $serial pull /sdcard/playground-bench.png (Join-Path $results "$name-$shot.png") | Out-Null
                }
            }
        } finally {
            Start-Sleep -Seconds 2
            Stop-Process -Id $recorder.Id -Force -Confirm:$false
            & $adb -s $serial shell am force-stop $package
            & $adb -s $serial shell rm -f /sdcard/playground-bench.png
        }
        if (-not $done) { throw "The bench did not finish. See $log" }
        $errors += @(Select-String -Path $log -Pattern ' E Unity ').Count

        # The headset logs a line a second; a line belongs to the case that was showing when it was written.
        $key = $null
        $skip = 0
        foreach ($line in [IO.File]::ReadLines($log)) {
            if ($line -match '\[PlaygroundBench\] begin \d+ (\w+) (\S+) ') {
                $key = "$scene|$($Matches[1])|$($Matches[2])"
                $skip = 1
                if (-not $times.Contains($key)) {
                    $times[$key] = New-Object System.Collections.Generic.List[double]
                    $rates[$key] = New-Object System.Collections.Generic.List[double]
                    $stale[$key] = New-Object System.Collections.Generic.List[double]
                    $captures[$key] = 0
                }
            } elseif ($line -match '\[PlaygroundBench\] (end \d|setup)') {
                if ($key -and $line -match 'captures=(\d+)') { $captures[$key] += [int]$Matches[1] }
                if ($line -match 'setup') { Write-Host "  $($line.Substring($line.IndexOf('[PlaygroundBench]')))" }
                $key = $null
            } elseif ($key -and $line -match 'VrApi.*FPS=(\d+)/\d+.*App=([\d.]+)ms') {
                $rate = [double]$Matches[1]
                $gpu = [double]::Parse($Matches[2], $invariant)
                if ($skip -gt 0) { $skip--; continue }
                $rates[$key].Add($rate)
                if ($line -match 'Stale=(\d+)') { $stale[$key].Add([double]$Matches[1]) }
                $times[$key].Add($gpu)
                if ($line -match 'CPU\d?/GPU=\d+/(\d+),\d+/(\d+)MHz') { $levels["$($Matches[1]) at $($Matches[2]) MHz"] = $true }
            }
        }
    }
}

$summary = foreach ($key in $times.Keys) {
    $scene, $view, $case = $key.Split('|')
    $line = [string]::Format($invariant, '{0,-26} {1,-6} {2,-28} GPU {3,6:F2} ms, {4,3:F0} FPS, {5:F1} stale a second ({6} samples)', $scene, $view, $case,
        (Get-Median $times[$key]), (Get-Median $rates[$key]), ($stale[$key] | Measure-Object -Average).Average, $times[$key].Count)
    if ($captures[$key] -gt 0) { $line += ", $($captures[$key]) probe captures" }
    $line
}
$summary = @($summary) + "GPU levels and clocks seen: $(($levels.Keys | Sort-Object) -join ', ')" + "Unity errors in the logs: $errors"
$summary | Out-File -FilePath (Join-Path $results 'summary.txt') -Encoding utf8
$summary | ForEach-Object { Write-Host $_ }
Write-Host "Results in $results"
