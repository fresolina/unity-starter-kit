# Measures what Dynamic Sky costs on a connected Quest: installs the demo, starts it in the Sky sample with its bench
# (packages/dynamic-sky/Samples~/Sky/Scripts/SkyBench.cs), and reads the headset's own GPU time while each case shows.
# The first case draws no sky; the others are reported as their difference to it. Each case is also screenshot once, into
# the results folder: look at them, since a wrong picture is measured as willingly as a right one. The headset has to be
# awake and unlocked, worn or kept awake, for the whole run (about 20 minutes).
#
#   scripts\quest-sky-bench.ps1
#   scripts\quest-sky-bench.ps1 -NoBuild -Seconds 12
#   scripts\quest-sky-bench.ps1 -NoBuild -LooksOnly -Only 'sunset, air' -SunsetElevation -9
#
# -LooksOnly only takes the screenshots; -Only keeps the cases with the text in their name.
#
# Building needs the Editor closed: a project opens in one Editor at a time.

param(
    [switch]$NoBuild,
    # How long each case is shown; the first Settle seconds are left out.
    [int]$Seconds = 10,
    [int]$Settle = 4,
    [string]$Apk = '',
    [switch]$LooksOnly,
    [string]$Only = '',
    [string]$SunsetElevation = '',
    [int]$TimeoutMinutes = 30
)

$ErrorActionPreference = 'Stop'
$package = 'com.acurati.demo'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\project-demo')).Path
if (-not $Apk) { $Apk = Join-Path $project 'Builds\Quest\demo.apk' }
$results = Join-Path $project 'Builds\Quest\sky-bench'

$adb = (Get-Command adb -ErrorAction SilentlyContinue).Source
if (-not $adb) {
    # The hub's folder was renamed in an update. Under a 32-bit parent (an old Git Bash), ProgramFiles is the x86 folder.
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
        throw 'The headset shows its lock screen. Put it on, unlock it, and run this again (with -NoBuild if it is built).'
    }
}
Assert-Unlocked

if (-not $NoBuild) {
    . (Join-Path $PSScriptRoot 'unity-batch.ps1')
    Invoke-UnityBatch -Project $project -Target 'Android' -Method 'Acurati.Demo.Editor.DemoBuild.Quest' -Output $Apk
}
if (-not (Test-Path $Apk)) { throw "There is no build at $Apk. Run without -NoBuild." }
if (Test-Path $results) { Remove-Item -LiteralPath $results -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force $results | Out-Null

Write-Host 'Installing'
if ((& $adb -s $serial install -r -g $Apk | Out-String) -notmatch 'Success') { throw 'Installing failed.' }
$activity = (& $adb -s $serial shell cmd package resolve-activity --brief $package | Select-Object -Last 1).Trim()

Assert-Unlocked
& $adb -s $serial shell am force-stop $package
& $adb -s $serial logcat -c
$log = Join-Path $results 'log.txt'
$recorder = Start-Process $adb -ArgumentList "-s $serial logcat" -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
try {
    # The inner quotes are for the device's shell: the arguments reach Unity as one string extra.
    $arguments = "-demoScene Sky -skyBench $Seconds"
    if ($LooksOnly) { $arguments += ' -skyLooksOnly' }
    # Unity splits the string at spaces: the text travels with underscores for them.
    if ($Only) { $arguments += " -skyOnly $($Only.Replace(' ', '_'))" }
    if ($SunsetElevation) { $arguments += " -skySunset $SunsetElevation" }
    & $adb -s $serial shell "am start -n '$activity' -e unity '$arguments'" | Out-Null
    Write-Host 'Started: keep the headset on, or awake, until it is done'
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $done = $false
    $seen = @{}
    while (-not $done -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        # From the recording, not the device's buffer: reading that out takes seconds, longer than a look lasts.
        $lines = @(Get-Content $log -Tail 4000 -ErrorAction SilentlyContinue | Select-String -SimpleMatch '[SkyBench]')
        $done = [bool]($lines | Select-String -SimpleMatch '[SkyBench] Done')
        $look = $lines | Select-Object -Last 1
        if ($look -and $look.Line -match '\[SkyBench\] look (.+?)\s*$' -and -not $seen[$Matches[1]]) {
            $name = $Matches[1]
            $seen[$name] = $true
            Write-Host "  look: $name"
            Start-Sleep -Milliseconds 4000
            # Through a file on the device: PowerShell would damage the bytes of a redirected image.
            & $adb -s $serial shell screencap -p /sdcard/sky-bench.png
            $file = '{0:D2}-{1}.png' -f $seen.Count, ($name -replace '[^\w]+', '-')
            & $adb -s $serial pull /sdcard/sky-bench.png (Join-Path $results $file) | Out-Null
        }
    }
} finally {
    Start-Sleep -Seconds 2
    Stop-Process -Id $recorder.Id -Force -Confirm:$false
    & $adb -s $serial shell am force-stop $package
    & $adb -s $serial shell rm -f /sdcard/sky-bench.png
}
if (-not $done) { throw "The bench did not finish. See $log" }

# The headset logs a line a second with the app's GPU time and the clock levels. A line belongs to the case that was
# showing when it was written, once the case has settled.
$invariant = [Globalization.CultureInfo]::InvariantCulture
$times = [ordered]@{}
$levels = @{}
$case = $null
$skip = 0
foreach ($line in [IO.File]::ReadLines($log)) {
    if ($line -match '\[SkyBench\] begin \d+ (.+?)\s*$') {
        $case = $Matches[1]
        $skip = $Settle
        if (-not $times.Contains($case)) { $times[$case] = New-Object System.Collections.Generic.List[double] }
    } elseif ($line -match '\[SkyBench\] end ') {
        $case = $null
    } elseif ($case -and $line -match 'VrApi.*App=([\d.]+)ms') {
        $gpu = [double]::Parse($Matches[1], $invariant)
        if ($skip -gt 0) { $skip--; continue }
        $times[$case].Add($gpu)
        if ($line -match 'CPU\d?/GPU=\d+/(\d+),\d+/(\d+)MHz') { $levels["$($Matches[1]) at $($Matches[2]) MHz"] = $true }
    }
}

function Get-Median($list) {
    if ($list.Count -eq 0) { return [double]::NaN }
    $sorted = @($list | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

$base = $null
$summary = foreach ($name in $times.Keys) {
    $median = Get-Median $times[$name]
    if ($null -eq $base) { $base = $median }
    [string]::Format($invariant, '{0,-48} GPU {1,6:F2} ms, over the first case {2,6:F2} ms ({3} samples)', $name, $median, ($median - $base), $times[$name].Count)
}
$summary = @($summary) + "GPU levels and clocks seen: $(($levels.Keys | Sort-Object) -join ', ')"
# A sky that is not drawn costs what no sky costs, and would pass as a very fast one.
$flat = @($times.Keys | Select-Object -Skip 1 | Where-Object { (Get-Median $times[$_]) - $base -lt 0.05 })
if ($flat.Count) { $summary += "WARNING: no cost over the first case, so probably no sky was drawn: $($flat -join '; ')" }
$summary | Out-File -FilePath (Join-Path $results 'summary.txt') -Encoding utf8
$summary | ForEach-Object { Write-Host $_ }
Write-Host "Unity errors in the log: $(@(Select-String -Path $log -Pattern ' E Unity ').Count)"
Write-Host "Results in $results"
