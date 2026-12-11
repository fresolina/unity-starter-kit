# Profiles a demo scene on a connected Quest with the headset's own GPU profiler (ovrgpuprofiler): a render stage trace,
# which says how long each render target and compute pass takes, and the realtime shader and memory counters. Takes one
# or more APKs, installed in turn, to compare builds; without one, profiles the installed demo. Writes to
# project-demo/Builds/Quest/profile and prints the counters side by side. The headset has to be awake and unlocked.
# Times under the profiler are higher than without it: compare profiles with each other only.
#
#   scripts\quest-gpu-profile.ps1
#   scripts\quest-gpu-profile.ps1 -Apk before.apk, after.apk -Scene 'Rooms,_baked_GI'

param(
    [string[]]$Apk = @(),
    # As in the demo catalogue, with underscores for spaces.
    [string]$Scene = 'Playground_2_(baked_GI)',
    [string]$BenchArguments = '',
    # Before profiling, for the scene to load and its textures to be baked.
    [int]$Settle = 20
)

$ErrorActionPreference = 'Stop'
$package = 'com.acurati.demo'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\project-demo')).Path
$results = Join-Path $project 'Builds\Quest\profile'
$invariant = [Globalization.CultureInfo]::InvariantCulture
# IDs of `ovrgpuprofiler -m`.
$metrics = '2,4,7,8,9,11,12,13,17,18,19,22,25,26,27,32,33,34,36,38,39,41,43'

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

New-Item -ItemType Directory -Force $results | Out-Null
$builds = if ($Apk) { $Apk } else { @('installed') }
$columns = [ordered]@{}
# The driver records render stages only for apps started while this is on. Switched off again below.
& $adb -s $serial shell ovrgpuprofiler -e | Out-Null
try {
    foreach ($build in $builds) {
        $name = [IO.Path]::GetFileNameWithoutExtension($build)
        if ($Apk) {
            $install = (& $adb -s $serial install -r -g $build | Out-String)
            if ($install -notmatch 'Success') { throw "Installing $build failed: $install" }
        }
        & $adb -s $serial shell input keyevent KEYCODE_WAKEUP
        & $adb -s $serial shell am force-stop $package
        & $adb -s $serial logcat -c
        & $adb -s $serial shell "am start -n '$package/com.unity3d.player.UnityPlayerGameActivity' -e unity '-demoScene $Scene $BenchArguments'" | Out-Null
        Start-Sleep -Seconds $Settle
        if (-not (& $adb -s $serial shell pidof $package)) { throw "The app is not running for $build." }
        $trace = Join-Path $results "$name-trace.txt"
        # One string: PowerShell splits a bare -t0.1 into two arguments.
        & $adb -s $serial shell 'ovrgpuprofiler -t0.1' | Out-File -FilePath $trace -Encoding utf8
        $counters = @(& $adb -s $serial shell "timeout 8 ovrgpuprofiler -r'$metrics'")
        $counters | Out-File -FilePath (Join-Path $results "$name-counters.txt") -Encoding utf8
        # With -BenchArguments '-bakedGiProfile': what Baked GI composed, a line a second.
        & $adb -s $serial logcat -d -s Unity | Select-String -SimpleMatch '[BakedGiProfile]' | Select-Object -Last 8 |
            ForEach-Object { "$name $($_.Line.Substring($_.Line.IndexOf('[BakedGiProfile]')))" }
        & $adb -s $serial shell am force-stop $package

        $samples = [ordered]@{}
        foreach ($line in $counters) {
            if ($line -notmatch '^(.+?)\s*:\s*([\d.]+)\s*$') { continue }
            $key = $Matches[1]
            if (-not $samples.Contains($key)) { $samples[$key] = New-Object System.Collections.Generic.List[double] }
            $samples[$key].Add([double]::Parse($Matches[2], $invariant))
        }
        if ($samples.Count -eq 0) { throw "The profiler gave no counters for $build." }
        $column = [ordered]@{}
        foreach ($key in $samples.Keys) {
            $sorted = @($samples[$key] | Sort-Object)
            $column[$key] = $sorted[[int][Math]::Floor($sorted.Count / 2)]
        }
        $columns[$name] = $column
    }
} finally {
    & $adb -s $serial shell ovrgpuprofiler -d | Out-Null
}

$names = @($columns.Keys)
$table = @(('{0,-42}' -f 'Counter (median)') + (($names | ForEach-Object { '{0,18}' -f $_ }) -join ''))
foreach ($key in $columns[$names[0]].Keys) {
    $table += ('{0,-42}' -f $key) + (($names | ForEach-Object {
                $value = $columns[$_][$key]
                if ($value -ge 1e6) { '{0,18}' -f ($value / 1e6).ToString('F1', $invariant).Insert(0, '') + ' M' } else { '{0,18}' -f $value.ToString('F3', $invariant) }
            }) -join '')
}
$table | Out-File -FilePath (Join-Path $results 'counters.txt') -Encoding utf8
$table
"Results in $results"
