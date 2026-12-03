# Runs the demo on a connected Quest: builds and installs it, lets it visit every scene, and saves a screenshot of
# each, the frame times and the log to project-demo/Builds/Quest/smoke.
#
#   scripts\quest-smoke.ps1
#   scripts\quest-smoke.ps1 -NoBuild -Seconds 20
#
# Without a headset it says so and succeeds: the headset is never a requirement. Run it by hand, not from CI.
# Close the Editor first: a project opens in one Editor at a time.

param(
    [switch]$NoBuild,
    # How long each scene is shown; the second half is measured.
    [int]$Seconds = 16,
    [int]$TimeoutMinutes = 12
)

$ErrorActionPreference = 'Stop'
$package = 'com.acurati.demo'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\project-demo')).Path
$apk = Join-Path $project 'Builds\Quest\demo.apk'
$results = Join-Path $project 'Builds\Quest\smoke'

function Find-Adb {
    $command = Get-Command adb -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    foreach ($programFiles in @($env:ProgramW6432, $env:ProgramFiles)) {
        if (-not $programFiles) { continue }
        # The hub's folder was renamed in an update.
        foreach ($hub in 'Meta VR Developer Hub', 'Meta Quest Developer Hub') {
            $path = Join-Path $programFiles "$hub\resources\bin\adb.exe"
            if (Test-Path $path) { return $path }
        }
    }
    return $null
}

$adb = Find-Adb
if (-not $adb) { Write-Host 'skipped: no headset (adb was not found)'; exit 0 }

# The first connected device that is a Quest, so a phone on the same computer is left alone.
$serial = $null
foreach ($line in (& $adb devices)) {
    if ($line -notmatch '^(\S+)\s+device$') { continue }
    $candidate = $Matches[1]
    $model = (& $adb -s $candidate shell getprop ro.product.model | Out-String).Trim()
    if ($model -match 'Quest') { $serial = $candidate; break }
}
if (-not $serial) { Write-Host 'skipped: no headset'; exit 0 }
$battery = [regex]::Match((& $adb -s $serial shell dumpsys battery | Out-String), 'level: (\d+)').Groups[1].Value
Write-Host "$model ($serial), battery $battery %"

# A locked headset starts no app: it keeps the launch until it is unlocked. Said here, not after the build.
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
    Invoke-UnityBatch -Project $project -Target 'Android' -Method 'Acurati.Demo.Editor.DemoBuild.Quest' -Output $apk
}
if (-not (Test-Path $apk)) { throw "There is no build at $apk. Run without -NoBuild." }

if (Test-Path $results) { Remove-Item -LiteralPath $results -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force $results | Out-Null

Write-Host 'Installing'
$install = (& $adb -s $serial install -r -g $apk | Out-String)
if ($install -notmatch 'Success') { throw "Installing failed: $install" }
$activity = (& $adb -s $serial shell cmd package resolve-activity --brief $package | Select-Object -Last 1).Trim()
if ($activity -notmatch '/') { throw "The app has no activity to start: $activity" }

Assert-Unlocked
& $adb -s $serial logcat -c
# Recorded from the start: the headset's own buffer holds only a minute or two.
$log = Join-Path $results 'log.txt'
$recorder = Start-Process $adb -ArgumentList "-s $serial logcat" -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
& $adb -s $serial shell am force-stop $package
# The inner quotes are for the device's shell: the arguments reach Unity as one string extra.
& $adb -s $serial shell "am start -n '$activity' -e unity '-demoTour $Seconds'" | Out-Null
Write-Host "Started; $Seconds s a scene"

$seen = @{}
$done = $false
$started = $false
$startDeadline = (Get-Date).AddSeconds(30)
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
while (-not $done -and (Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 1
    foreach ($line in (& $adb -s $serial logcat -d -s Unity)) {
        $at = $line.IndexOf('[DemoTour]')
        if ($at -lt 0) { continue }
        $message = $line.Substring($at + 10).Trim()
        if ($seen[$message]) { continue }
        $seen[$message] = $true
        Write-Host "  $message"
        Add-Content -Path (Join-Path $results 'frame-times.txt') -Value $message -Encoding utf8
        if ($message -eq 'Done') { $done = $true; break }
        if ($message -match '^(.+?): [\d.]+ ms') {
            $name = $Matches[1] -replace '[^\w]+', '-'
            # Through a file on the device: PowerShell would damage the bytes of a redirected image.
            & $adb -s $serial shell screencap -p /sdcard/demo-smoke.png
            & $adb -s $serial pull /sdcard/demo-smoke.png (Join-Path $results "$name.png") | Out-Null
        }
    }
    if ($done) { break }
    if (& $adb -s $serial shell pidof $package) {
        $started = $true
    } elseif ($started) {
        Write-Host 'The app is not running any more.'
        break
    } elseif ((Get-Date) -gt $startDeadline) {
        Write-Host 'The app did not start. The headset may be showing a dialog.'
        break
    }
}

Start-Sleep -Seconds 2
Stop-Process -Id $recorder.Id -Force -Confirm:$false
& $adb -s $serial shell rm -f /sdcard/demo-smoke.png
& $adb -s $serial shell am force-stop $package

$problems = Select-String -Path $log -Pattern ' E Unity ', 'FATAL EXCEPTION', 'Fatal signal' |
    Where-Object { $_.Line -match '\S' } | Select-Object -First 20
foreach ($problem in $problems) { Write-Host "  $($problem.Line)" }

# The frame rate stops at the display's; the headset's own GPU time says how much is left. It logs one line a second.
$gpu = @()
$summary = foreach ($line in [IO.File]::ReadLines($log)) {
    if ($line -match 'VrApi.*App=([\d.]+)ms') {
        $gpu += [double]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture)
    } elseif ($line -match '\[DemoTour\] (.+?): ([\d.]+) ms a frame') {
        $name = $Matches[1]
        $frame = $Matches[2]
        $measured = @($gpu | Select-Object -Last ([Math]::Max(1, [int]($Seconds / 2) - 1)) | Sort-Object)
        $median = if ($measured) { $measured[[int][Math]::Floor($measured.Count / 2)].ToString('F1', [Globalization.CultureInfo]::InvariantCulture) } else { '-' }
        '{0,-26} {1,7} ms a frame, GPU {2,6} ms' -f $name, $frame, $median
        $gpu = @()
    }
}
$summary | Out-File -FilePath (Join-Path $results 'summary.txt') -Encoding utf8
$summary | ForEach-Object { Write-Host $_ }
Write-Host "Unity errors in the log: $(@(Select-String -Path $log -Pattern ' E Unity ').Count), warnings: $(@(Select-String -Path $log -Pattern ' W Unity ').Count)"
Write-Host "Results in $results"
if (-not $done) { throw "The tour did not finish. See $log" }
