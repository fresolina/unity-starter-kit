# Builds the demo for the web (WebGPU) into project-demo/Builds/Web, with a web build profile, which brings the
# template that offers visitors an update.
#
#   scripts\build-web.ps1
#   scripts\build-web.ps1 -Serve        then serves it on http://localhost:8080
#   scripts\build-web.ps1 -BuildProfile 'Web - Mobile - Release'
#
# After a build it checks, in a headless Chrome or Edge, whether Unity still needs the template's touch workaround
# (about a minute). The script fails when it no longer does: remove the workaround then.
#
# CI builds the same profile on a release and publishes it to the preview site (.github/workflows/webgl-pages.yml).
# Close the Editor first: a project opens in one Editor at a time. Needs the Editor's Web Build Support module.

param(
    [switch]$Serve,
    [switch]$NoBuild,
    [int]$Port = 8080,
    [string]$BuildProfile = 'Web - Desktop - Release'
)

$ErrorActionPreference = 'Stop'
$project = (Resolve-Path (Join-Path $PSScriptRoot '..\project-demo')).Path
$output = Join-Path $project 'Builds\Web'

if (-not $NoBuild) {
    $profilePath = "Assets/Settings/Build Profiles/$BuildProfile.asset"
    if (-not (Test-Path -LiteralPath (Join-Path $project $profilePath))) { throw "There is no build profile at $profilePath." }
    # The files are named by their content, so an earlier build's would stay beside the new ones and be deployed too.
    $files = Join-Path $output 'Build'
    if (Test-Path -LiteralPath $files) { Remove-Item -LiteralPath $files -Recurse -Force }
    . (Join-Path $PSScriptRoot 'unity-batch.ps1')
    Invoke-UnityBatch -Project $project -Target 'WebGL' -Method 'Acurati.Demo.Editor.DemoBuild.Web' -Output $output -BuildProfile $profilePath

    $page = Get-Content -LiteralPath (Join-Path $output 'index.html') -Raw
    if ($page -match 'delete WebAssembly\.Suspending') {
        if (Get-Command node -ErrorAction SilentlyContinue) {
            node (Join-Path $PSScriptRoot 'check-web-touch.js') $output
            if ($LASTEXITCODE -eq 2) {
                throw ("The build succeeded, but Unity no longer needs the touch workaround. Remove its script from " +
                    "packages/starter-kit/Editor/ProjectSetup/WebPage~/index.html and the demo's copy, then scripts/check-web-touch.js and this check.")
            }
            if ($LASTEXITCODE -ne 0) { Write-Warning 'Could not check whether the touch workaround is still needed.' }
        } else {
            Write-Warning 'Checking whether the touch workaround is still needed takes Node.js.'
        }
    }
}

if ($Serve) {
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw 'Serving needs Node.js.' }
    node (Join-Path $PSScriptRoot 'serve-web.js') $output $Port
}
