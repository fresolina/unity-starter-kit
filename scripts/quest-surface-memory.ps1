# Measures how many 2048 x 2048 baked texture sets of Procedural Materials a connected Quest holds: installs the demo, has it make
# one more every few seconds (project-demo/Assets/Demo/Scripts/SurfaceMemory.cs), and reads the device's memory after each.
# It stops the app when the system warns of low memory, when less than -FloorMB is available, when the app dies or at -Most.
# The headset has to be awake and unlocked, worn or kept awake.
#
#   scripts\quest-surface-memory.ps1
#   scripts\quest-surface-memory.ps1 -NoBuild -Most 20
#
# Building needs the Editor closed: a project opens in one Editor at a time.

param(
    [switch]$NoBuild,
    [int]$Most = 70,
    [int]$FloorMB = 500,
    [int]$TimeoutMinutes = 10
)

$ErrorActionPreference = 'Stop'
$package = 'com.acurati.demo'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\project-demo')).Path
$apk = Join-Path $project 'Builds\Quest\demo.apk'
$results = Join-Path $project 'Builds\Quest\surface-memory'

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
        throw 'The headset shows its lock screen. Put it on, unlock it, and run this again (with -NoBuild if it is built).'
    }
}

function Get-Memory {
    $available = [regex]::Match((& $adb -s $serial shell cat /proc/meminfo | Out-String), 'MemAvailable:\s+(\d+)').Groups[1].Value
    $app = [regex]::Match((& $adb -s $serial shell dumpsys meminfo $package | Out-String), 'TOTAL PSS:\s+(\d+)').Groups[1].Value
    [pscustomobject]@{ Available = [int]([long]$available / 1024); App = [int]([long]('0' + $app) / 1024) }
}

Assert-Unlocked
if (-not $NoBuild) {
    . (Join-Path $PSScriptRoot 'unity-batch.ps1')
    Invoke-UnityBatch -Project $project -Target 'Android' -Method 'Acurati.Demo.Editor.DemoBuild.Quest' -Output $apk
}
if (-not (Test-Path $apk)) { throw "There is no build at $apk. Run without -NoBuild." }
if (Test-Path $results) { Remove-Item -LiteralPath $results -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force $results | Out-Null

Write-Host 'Installing'
if ((& $adb -s $serial install -r -g $apk | Out-String) -notmatch 'Success') { throw 'Installing failed.' }
$activity = (& $adb -s $serial shell cmd package resolve-activity --brief $package | Select-Object -Last 1).Trim()

Assert-Unlocked
& $adb -s $serial shell am force-stop $package
& $adb -s $serial logcat -c
$log = Join-Path $results 'log.txt'
$recorder = Start-Process $adb -ArgumentList "-s $serial logcat" -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
$rows = @()
$end = 'timed out'
try {
    & $adb -s $serial shell "am start -n '$activity' -e unity '-demoScene Procedural_materials_gallery -surfaceMemory $Most'" | Out-Null
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $seen = @{}
    $started = $false
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $lines = @(Get-Content $log -Tail 6000 -ErrorAction SilentlyContinue | Select-String -SimpleMatch '[SurfaceMemory]')
        foreach ($line in $lines) {
            if ($line.Line -notmatch '\[SurfaceMemory\] (start|set \d+)(.*?)\s*$' -or $seen[$Matches[1]]) { continue }
            $key = $Matches[1]
            $text = $key + $Matches[2]
            $seen[$key] = $true
            $memory = Get-Memory
            $row = "$text; the app $($memory.App) MB, $($memory.Available) MB available"
            $rows += $row
            Write-Host "  $row"
            if ($memory.Available -lt $FloorMB) { $end = "stopped: less than $FloorMB MB available" }
        }
        if ($end -like 'stopped*') { break }
        if ($lines | Select-String -SimpleMatch '[SurfaceMemory] low memory') { $end = 'stopped: the system warned of low memory'; break }
        if ($lines | Select-String -SimpleMatch '[SurfaceMemory] Done') { $end = "done: all $Most sets"; break }
        if (& $adb -s $serial shell pidof $package) { $started = $true } elseif ($started) { $end = 'the app died'; break }
    }
    & $adb -s $serial shell screencap -p /sdcard/surface-memory.png
    & $adb -s $serial pull /sdcard/surface-memory.png (Join-Path $results 'end.png') | Out-Null
} finally {
    Start-Sleep -Seconds 2
    Stop-Process -Id $recorder.Id -Force -Confirm:$false
    & $adb -s $serial shell am force-stop $package
    & $adb -s $serial shell rm -f /sdcard/surface-memory.png
}

$gpu = @(Select-String -Path $log -Pattern 'VrApi.*FPS=(\d+)/\d+.*App=([\d.]+)ms' | Select-Object -Last 3 | ForEach-Object { "$($_.Matches[0].Groups[1].Value) FPS, GPU $($_.Matches[0].Groups[2].Value) ms" })
$summary = @($rows) + @($end, "Last seconds: $($gpu -join '; ')")
$summary | Out-File -FilePath (Join-Path $results 'summary.txt') -Encoding utf8
Write-Host $end
Write-Host "Last seconds: $($gpu -join '; ')"
Write-Host "Unity errors in the log: $(@(Select-String -Path $log -Pattern ' E Unity ').Count)"
Select-String -Path $log -Pattern 'lowmemorykiller.*acurati|Out of memory|VK_ERROR_OUT' | Select-Object -First 5 | ForEach-Object { Write-Host $_.Line }
Write-Host "Results in $results"
