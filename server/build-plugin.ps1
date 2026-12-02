# Builds the Unity client plugin (server/plugin) and copies it into the package.
#
#   Windows x64  lsk_plugin.dll      Editor and desktop players
#   WebGL        liblsk_plugin.a     linked into the WebGL player
#
# Needs Rust (rustup) with the wasm32-unknown-unknown target:
#   rustup target add wasm32-unknown-unknown
#
# Close the Unity Editor first: it keeps the DLL loaded once play mode has used it.

$ErrorActionPreference = 'Stop'
$server = $PSScriptRoot
$plugins = Join-Path $server '..\packages\starter-kit\Runtime\Network\Plugins'

Push-Location $server
try {
    cargo build -p lsk-plugin --release
    if ($LASTEXITCODE -ne 0) { throw 'The Windows build failed.' }
    Copy-Item 'target\release\lsk_plugin.dll' (Join-Path $plugins 'x86_64\lsk_plugin.dll') -Force

    # A static library only: Unity's own toolchain links it, so no Emscripten is needed here.
    cargo rustc -p lsk-plugin --release --target wasm32-unknown-unknown --crate-type staticlib
    if ($LASTEXITCODE -ne 0) { throw 'The WebGL build failed.' }
    Copy-Item 'target\wasm32-unknown-unknown\release\liblsk_plugin.a' (Join-Path $plugins 'WebGL\liblsk_plugin.a') -Force
} finally {
    Pop-Location
}
Write-Host "Plugins copied to $plugins"
