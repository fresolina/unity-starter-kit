# Dot-sourced by build-web.ps1 and quest-smoke.ps1.

# Runs a build method in a batch mode Editor of the project's own version, and throws when it fails.
function Invoke-UnityBatch {
    param([string]$Project, [string]$Target, [string]$Method, [string]$Output, [string]$BuildProfile = '')

    $versionFile = Join-Path $Project 'ProjectSettings\ProjectVersion.txt'
    $version = [regex]::Match([IO.File]::ReadAllText($versionFile), 'm_EditorVersion: (\S+)').Groups[1].Value
    # ProgramW6432: in a 32-bit shell ProgramFiles is the (x86) folder.
    $programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $editor = Join-Path $programFiles "Unity\$version\Editor\Unity.exe"
    if ($env:UNITY_EDITOR) { $editor = $env:UNITY_EDITOR }
    if (-not (Test-Path $editor)) { throw "Unity $version is not at $editor. Set UNITY_EDITOR to its path." }

    if (Test-Path (Join-Path $Project 'Temp\UnityLockfile')) {
        $running = Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" | Where-Object { $_.CommandLine -match 'project-demo' }
        if ($running) { throw 'The project is open in an Editor. Close it first.' }
    }

    $log = Join-Path $Project "Logs\build-$Target.log"
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Write-Host "Building for $Target with Unity $version; the log is $log"
    $arguments = @('-batchmode', '-quit', '-projectPath', "`"$Project`"",
        '-executeMethod', $Method, '-demoOutput', "`"$Output`"", '-logFile', "`"$log`"")
    # A build profile brings its platform, so it takes the place of the build target.
    $arguments += if ($BuildProfile) { '-activeBuildProfile', "`"$BuildProfile`"" } else { '-buildTarget', $Target }
    $process = Start-Process $editor -ArgumentList $arguments -PassThru -Wait
    Select-String -Path $log -Pattern '\[DemoBuild\]|error CS|^Error|BuildFailedException' | Select-Object -First 15 |
        ForEach-Object { Write-Host $_.Line }
    if ($process.ExitCode -ne 0) { throw "The $Target build failed with exit code $($process.ExitCode). See $log" }
}
