# Measures Texel Linked Realtime GI on a connected Quest with the demo's bench
# (project-demo/Assets/Demo/Scripts/TexelLinkedGiBench.cs), in the Rooms sample from its own view.
#   Update: the GPU time of a frame and of each of the update's dispatches, with nothing changing, a lamp flickering, the
#     flashlight or the sun turning and a door swinging, each with realtime shadows and without (about 5 minutes).
#   Pixel: what reading the light costs per pixel, with contact occlusion and Reflections Follow Light switched off in turn and
#     without GI, and soft shadows against hard (about 5 minutes).
#   Trace: the Pixel bench's cases under the headset's own profiler, which tells the eye texture's shading from the compositor's
#     interruptions and counts instructions and texture reads per pixel. A start of the app per case (about 6 minutes).
# With -Scene Playground2 the Update bench runs there instead: nothing changing, the candles flickering, the sky moving, both as in
# play, and the front and the cabin's door swinging, the latter also without its candle's bounce and both with all the geometry drawn from
# every light, from where the player starts and from inside the house; and the Pixel bench its cases from both.
# -Gi Baked measures a copy of that scene lit by Baked GI in the same way, to compare with. Make the copy first, with
# scripts/GiComparisonScene.cs in the open Editor, then close the Editor, build once, and run the two in turn.
# -Gi Traced does the same for Traced Surface GI, whose doors are measured with -Scene Rooms, in its own Rooms sample.
# Compare numbers from one GPU clock only. The script never sets the GPU level; it records the clock during every case and
# says so when it was not the same throughout. The headset has to be awake and unlocked for the whole run.
#
#   scripts\quest-texel-linked-gi-bench.ps1 -Build               # builds and installs the demo first; close the Editor
#   scripts\quest-texel-linked-gi-bench.ps1 -Bench Pixel
#   scripts\quest-texel-linked-gi-bench.ps1 -Scene Playground2
#   scripts\quest-texel-linked-gi-bench.ps1 -Scene Playground2 -Gi Baked
#   scripts\quest-texel-linked-gi-bench.ps1 -Summarise log.txt   # reads an earlier run's log again

param(
    [ValidateSet('Update', 'Pixel', 'Trace')]
    [string]$Bench = 'Update',
    [ValidateSet('Rooms', 'Playground2')]
    [string]$Scene = 'Rooms',
    [ValidateSet('TexelLinked', 'Baked', 'Traced')]
    [string]$Gi = 'TexelLinked',
    # Added to the results' folder, to keep several runs.
    [string]$Run = '',
    [switch]$Build,
    # Installs the last build again.
    [switch]$Install,
    [string]$Summarise = '',
    [int]$TimeoutMinutes = 12
)

$ErrorActionPreference = 'Stop'
$package = 'com.acurati.demo'
$tag = '[TexelLinkedGiBench]'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\project-demo')).Path
$apk = Join-Path $project 'Builds\Quest\texel-linked-gi.apk'
if ($Scene -eq 'Rooms' -and $Gi -eq 'Baked') { throw 'Baked GI is measured in Playground 2 only.' }
# As in the demo catalogue, with underscores for spaces.
$demoScene = if ($Scene -eq 'Rooms') { if ($Gi -eq 'Traced') { 'Rooms' } else { 'Rooms,_texel_linked_GI' } } elseif ($Gi -ne 'TexelLinked') { 'Playground_2_comparison' } else { 'Playground_2_(baked_GI)' }
$results = Join-Path $project "Builds\Quest\texel-linked-gi-$($Bench.ToLower())$(if ($Scene -ne 'Rooms') { "-$($Scene.ToLower())" })$(if ($Gi -ne 'TexelLinked') { "-$($Gi.ToLower())" })$(if ($Run) { "-$Run" })"
$invariant = [Globalization.CultureInfo]::InvariantCulture

function ConvertTo-Number([string]$text) { return [double]::Parse($text, $invariant) }
function Get-Median($list) {
    $sorted = @($list | Sort-Object)
    if ($sorted.Count -eq 0) { return [double]::NaN }
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}
function Format-Number([string]$format, [object[]]$values) { return [string]::Format($invariant, $format, $values) }

# A run's log as text: per case the frame, the clock and, where they were recorded, the markers.
function Get-Summary([string]$log) {
    $frames = [ordered]@{}; $means = [ordered]@{}; $markers = [ordered]@{}; $rates = @{}; $clocks = @{}; $heat = @()
    $key = $null
    $setup = ''
    foreach ($line in [IO.File]::ReadLines($log)) {
        if ($line -match '\[TexelLinkedGiBench\] setup (.+)$') { $setup = $Matches[1] }
        elseif ($line -match '\[TexelLinkedGiBench\] begin (\d) (\S+ \S+)') { $key = $Matches[2] }
        elseif ($line -match '\[TexelLinkedGiBench\] end (\d) (\S+ \S+) (.+)$') {
            $round = [int]$Matches[1] + 1; $case = $Matches[2]; $rest = $Matches[3]
            if (-not $frames.Contains($case)) { $frames[$case] = @(); $means[$case] = @() }
            $frames[$case] += "round ${round}: $rest"
            if ($rest -match 'gpuMean=([\d.]+)') { $means[$case] += ConvertTo-Number $Matches[1] }
            if ($Bench -eq 'Pixel') { $key = $null }
        } elseif ($line -match '\[TexelLinkedGiBench\] marked (\d) (\S+ \S+) (.+)$') {
            $frames[$Matches[2]] += "  with markers: $($Matches[3])"
            $key = $null
        } elseif ($line -match '\[TexelLinkedGiBench\] marker (\d) (\S+ \S+) name=(\S+) median=([\d.]+) p95=([\d.]+) changes=(\d+) of=(\d+)') {
            $id = "$($Matches[2])|$($Matches[3])"
            if (-not $markers.Contains($id)) { $markers[$id] = @() }
            $markers[$id] += Format-Number '{0,7:F3} (p95 {1:F3})' @((ConvertTo-Number $Matches[4]), (ConvertTo-Number $Matches[5]))
        } elseif ($key -and $line -match 'VrApi.*FPS=(\d+)/(\d+).*CPU\d?/GPU=\d+/(\d+),\d+/(\d+)MHz') {
            $clock = "level $($Matches[3]) at $($Matches[4]) MHz"
            $clocks[$clock] = 1 + $clocks[$clock]
            if (-not $rates.Contains($key)) { $rates[$key] = @() }
            $rates[$key] += [double]$Matches[1]
            if ($line -match 'Temp=([\d.]+)C') { $heat += ConvertTo-Number $Matches[1] }
        }
    }
    "Setup: $setup"
    $seen = ($clocks.Keys | Sort-Object | ForEach-Object { "$_ ($($clocks[$_]) s)" }) -join ', '
    if ($clocks.Count -eq 1) { "GPU clock: $seen, in every case" } else { "WARNING: the GPU clock was not the same throughout, so do not compare the cases: $seen" }
    if ($heat) { Format-Number 'Battery temperature: {0:F0} to {1:F0} C' @(($heat | Measure-Object -Minimum).Minimum, ($heat | Measure-Object -Maximum).Maximum) }
    if ($Bench -eq 'Pixel') {
        ''
        '{0,-34}{1,10}{2,18}{3,12}{4,8}' -f 'Frame, GPU ms (mean a round)', 'median', 'rounds', 'over GI off', 'FPS'
        foreach ($case in $means.Keys) {
            $median = Get-Median $means[$case]
            $off = Get-Median $means["gi-off $($case.Split(' ')[1])"]
            Format-Number '{0,-34}{1,10:F2}{2,18}{3,12:F2}{4,8:F0}' @($case, $median,
                (Format-Number '{0:F2} to {1:F2}' @(($means[$case] | Measure-Object -Minimum).Minimum, ($means[$case] | Measure-Object -Maximum).Maximum)),
                ($median - $off), (Get-Median $rates[$case]))
        }
    } else {
        foreach ($case in $frames.Keys) {
            '', $case
            $frames[$case] | ForEach-Object { "  $_" }
            "  $(Get-Median $rates[$case]) FPS"
            foreach ($id in $markers.Keys) {
                if ($id.StartsWith("$case|")) { '    {0,-36} {1}' -f $id.Split('|')[1], ($markers[$id] -join '   ') }
            }
        }
    }
    '', "Unity errors in the log: $(@(Select-String -Path $log -Pattern ' E Unity ').Count)"
}

# One case under the headset's profiler: medians over the trace's frames, and the counters'.
function Get-Profile([string]$trace, [string]$counters) {
    $eye = @(); $preempt = @(); $shadow = @{}; $frame = 0
    foreach ($line in [IO.File]::ReadLines($trace)) {
        if ($line -match '^--- Frame') { $frame++; continue }
        if ($line -match '^Surface.*MSAA 4') {
            if ($line -match 'Render : ([\d.]+)ms') { $eye += ConvertTo-Number $Matches[1] }
            $preempt += $(if ($line -match 'Preempt : ([\d.]+)ms') { ConvertTo-Number $Matches[1] } else { 0 })
        } elseif ($line -match '^Surface.*color 0 bit.*\|\s*([\d.]+) ms \|') { $shadow[$frame] = (ConvertTo-Number $Matches[1]) + $shadow[$frame] }
    }
    if ($eye.Count -eq 0) { throw "There is no eye texture in $trace" }
    $values = @{}
    foreach ($line in [IO.File]::ReadLines($counters)) {
        if ($line -notmatch '^(.+?)\s*:\s*([\d.]+)\s*$') { continue }
        $name = $Matches[1]; $value = ConvertTo-Number $Matches[2]
        if (-not $values.Contains($name)) { $values[$name] = @() }
        $values[$name] += $value
    }
    return [pscustomobject]@{
        Eye = Get-Median $eye; Low = ($eye | Measure-Object -Minimum).Minimum; High = ($eye | Measure-Object -Maximum).Maximum; Frames = $eye.Count
        Preempt = Get-Median $preempt; Shadow = $(if ($shadow.Count) { Get-Median $shadow.Values } else { 0 })
        Alu = Get-Median $values['ALU / Fragment']; Efu = Get-Median $values['EFU / Fragment']; Textures = Get-Median $values['Textures / Fragment']
        Read = (Get-Median $values['Read Total (Bytes/sec)']) / 1e6; Clock = @($values['GPU Frequency'] | ForEach-Object { [Math]::Round($_ / 1e6) } | Sort-Object -Unique)
    }
}

if ($Summarise) {
    if ($Bench -eq 'Trace') { throw 'A trace has no log to summarise.' }
    Get-Summary (Resolve-Path $Summarise).Path
    return
}

$adb = (Get-Command adb -ErrorAction SilentlyContinue).Source
if (-not $adb) {
    $adb = @($env:ProgramW6432, $env:ProgramFiles) | Where-Object { $_ } | ForEach-Object {
        Join-Path $_ 'Meta VR Developer Hub\resources\bin\adb.exe'
        Join-Path $_ 'Meta Quest Developer Hub\resources\bin\adb.exe'
    } | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $adb) { throw 'adb was not found.' }

if ($Build) {
    . (Join-Path $PSScriptRoot 'unity-batch.ps1')
    Invoke-UnityBatch -Project $project -Target 'Android' -Method 'Acurati.Demo.Editor.DemoBuild.Quest' -Output $apk
}
# Waited for by itself: -Wait would wait for the server that start-server leaves running, for ever.
function Invoke-Adb([string]$command) {
    $process = Start-Process $adb -ArgumentList $command -WindowStyle Hidden -PassThru
    if (-not $process.WaitForExit(30000)) { throw "adb $command did not finish." }
}
function Find-Headset {
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        foreach ($line in (& $adb devices)) {
            if ($line -notmatch '^(\S+)\s+device$') { continue }
            $candidate = $Matches[1]
            if ((& $adb -s $candidate shell getprop ro.product.model | Out-String) -match 'Quest') { return $candidate }
        }
        Start-Sleep -Milliseconds 300
    }
}
# A batch build stops the adb server, and one started right after it has listed no headset until it was started again.
Invoke-Adb 'start-server'
$serial = Find-Headset
if (-not $serial) {
    Invoke-Adb 'kill-server'
    Invoke-Adb 'start-server'
    $serial = Find-Headset
}
if (-not $serial) { throw 'No headset is connected.' }
if ($Build -or $Install) {
    $output = (& $adb -s $serial install -r -g $apk | Out-String)
    if ($output -notmatch 'Success') { throw "Installing failed: $output" }
}
$activity = (& $adb -s $serial shell cmd package resolve-activity --brief $package | Select-Object -Last 1).Trim()
if ($activity -notmatch '/') { throw 'The demo is not installed.' }
New-Item -ItemType Directory -Force $results | Out-Null

function Get-Battery { return [regex]::Match((& $adb -s $serial shell dumpsys battery | Out-String), 'level: (\d+)').Groups[1].Value }

# Starts the demo with the arguments and records its log until it holds $until; then runs $then, with the app still running.
function Invoke-Bench([string]$arguments, [string]$log, [string]$until, [scriptblock]$then) {
    & $adb -s $serial shell am force-stop $package
    & $adb -s $serial logcat -c
    $recorder = Start-Process $adb -ArgumentList "-s $serial logcat" -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
    $failure = 'it ran out of time'
    $reader = $null
    try {
        # The inner quotes are for the device's shell: the arguments reach Unity as one string extra.
        & $adb -s $serial shell "am start -n '$activity' -e unity '-demoScene $demoScene $arguments'" | Out-Null
        $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
        $started = (Get-Date).AddSeconds(90)
        $seen = $false
        # Only what is new: the log grows to tens of megabytes.
        $reader = New-Object IO.StreamReader([IO.File]::Open($log, 'Open', 'Read', 'ReadWrite'))
        $partial = ''
        while ($failure -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 250
            $lines = ($partial + $reader.ReadToEnd()).Split([char]10)
            $partial = $lines[-1]
            foreach ($line in $lines[0..($lines.Count - 2)]) {
                if ($line.Contains($tag)) { $seen = $true }
                if ($line.Contains("$tag $until")) { $failure = $null; break }
                if ($line.Contains("$tag Timed out")) { $failure = $line.Trim(); break }
                if ($line -match ' E CRASH .*signal|ActivityManager: Process com\.acurati\.demo .*has died') { $failure = "the app crashed: $($line.Trim())"; break }
            }
            if ($failure -and $failure -ne 'it ran out of time') { break }
            if ($recorder.HasExited) { $failure = 'adb stopped recording the log: was the headset disconnected?'; break }
            if (-not $seen -and (Get-Date) -gt $started) { $failure = 'it did not start within 90 s'; break }
        }
        if ($failure) { throw "The bench did not finish, as $failure. See $log" }
        if ($then) { & $then }
    } finally {
        if ($reader) { $reader.Dispose() }
        if (-not $recorder.HasExited) { Stop-Process -Id $recorder.Id -Force -Confirm:$false }
        & $adb -s $serial shell am force-stop $package
    }
}

& $adb -s $serial shell input keyevent KEYCODE_WAKEUP
Start-Sleep -Seconds 2
if ((& $adb -s $serial shell dumpsys deviceidle | Out-String) -match 'mScreenLocked=true') {
    throw 'The headset shows its lock screen. Put it on, unlock it, and run this again.'
}
$header = "GPU level pinned (debug.oculus.gpuLevel): '$((& $adb -s $serial shell getprop debug.oculus.gpuLevel | Out-String).Trim())', battery before: $(Get-Battery) %"
$log = Join-Path $results 'log.txt'
if ($Bench -ne 'Trace') {
    Invoke-Bench $(if ($Bench -eq 'Pixel') { '-texelLinkedGiPixelBench' } else { '-texelLinkedGiBench' }) $log 'Done' $null
    $summary = @($header) + @(Get-Summary $log)
} else {
    $profiles = [ordered]@{}
    # Each with the case it is compared with close by, so that a drift with time matters little.
    $cases = 'gi-off shadows', 'light-only shadows', 'no-occlusion shadows', 'no-reflection-scale shadows', 'still shadows', 'still hard-shadows', 'gi-off hard-shadows',
        'gi-off no-shadows', 'light-only no-shadows', 'no-occlusion no-shadows', 'no-reflection-scale no-shadows', 'still no-shadows'
    if ($Scene -ne 'Rooms') { $cases = 'gi-off start', 'light-only start', 'still start', 'gi-off inside', 'light-only inside', 'still inside' }
    # The driver records render stages only for apps started while this is on. Switched off again below.
    & $adb -s $serial shell ovrgpuprofiler -e | Out-Null
    try {
        foreach ($case in $cases) {
            $file = Join-Path $results $case.Replace(' ', '-')
            Invoke-Bench "-texelLinkedGiPixelBench -texelLinkedGiTrace $($case.Replace(' ', '/'))" "$file-log.txt" "begin 0 $case" {
                & $adb -s $serial shell 'ovrgpuprofiler -t0.3' | Out-File -FilePath "$file-trace.txt" -Encoding utf8
                & $adb -s $serial shell "timeout 5 ovrgpuprofiler -r'2,12,33,39,41,42'" | Out-File -FilePath "$file-counters.txt" -Encoding utf8
                # A wrong picture is measured as willingly as a right one; of the demo only, never of the room behind it.
                if (-not (& $adb -s $serial shell pidof $package)) { throw "The app was gone after tracing $case. See $file-log.txt" }
                & $adb -s $serial shell screencap -p /sdcard/texel-linked-gi-bench.png
                & $adb -s $serial pull /sdcard/texel-linked-gi-bench.png "$file.png" | Out-Null
                & $adb -s $serial shell rm -f /sdcard/texel-linked-gi-bench.png
            }
            $profiles[$case] = Get-Profile "$file-trace.txt" "$file-counters.txt"
        }
    } finally {
        & $adb -s $serial shell ovrgpuprofiler -d | Out-Null
    }
    $summary = @($header, "Times under the headset's profiler are higher than without it: compare them with each other only")
    $summary += '{0,-34}{1,9}{2,17}{3,12}{4,9}{5,9}{6,9}{7,7}{8,10}{9,10}' -f 'Eye texture shading, ms', 'median', 'frames', 'over GI off', 'preempt', 'shadow', 'ALU', 'EFU', 'textures', 'MB/s read'
    foreach ($case in $profiles.Keys) {
        $p = $profiles[$case]
        $summary += Format-Number '{0,-34}{1,9:F2}{2,17}{3,12:F2}{4,9:F2}{5,9:F2}{6,9:F1}{7,7:F1}{8,10:F2}{9,10:F0}' @($case, $p.Eye,
            (Format-Number '{0:F2} to {1:F2}' @($p.Low, $p.High)), ($p.Eye - $profiles["gi-off $($case.Split(' ')[1])"].Eye), $p.Preempt, $p.Shadow, $p.Alu, $p.Efu, $p.Textures, $p.Read)
    }
    $profileClocks = @($profiles.Values | ForEach-Object { $_.Clock } | Sort-Object -Unique)
    $summary += $(if ($profileClocks.Count -eq 1) { "GPU clock: $profileClocks MHz in every case" } else { "WARNING: the GPU clock was not the same throughout: $($profileClocks -join ', ') MHz" })
}
$summary += "Battery after: $(Get-Battery) %"
$summary | Out-File -FilePath (Join-Path $results 'summary.txt') -Encoding utf8
$summary
"Results in $results"
