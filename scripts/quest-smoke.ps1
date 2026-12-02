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
        $path = Join-Path $programFiles 'Meta Quest Developer Hub\resources\bin\adb.exe'
        if (Test-Path $path) { return $path }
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

$log = Join-Path $results 'log.txt'
& $adb -s $serial logcat -d | Out-File -FilePath $log -Encoding utf8
& $adb -s $serial shell rm -f /sdcard/demo-smoke.png
& $adb -s $serial shell am force-stop $package

$problems = Select-String -Path $log -Pattern ' E Unity ', 'FATAL EXCEPTION', 'Fatal signal' |
    Where-Object { $_.Line -match '\S' } | Select-Object -First 20
foreach ($problem in $problems) { Write-Host "  $($problem.Line)" }
Write-Host "Results in $results"
if (-not $done) { throw "The tour did not finish. See $log" }
