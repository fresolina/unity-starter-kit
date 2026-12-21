# Builds the Unity plugins and copies them into the package.
#
#   lsk_plugin.dll      Windows x64   the demo's world (server/plugin): Editor and desktop players
#   liblsk_plugin.a     WebGL         the same, linked into the WebGL player
#   lsk_test.dll        Windows x64   the C# client's tests only (server/testplugin): the real
#                                     server, the reference Rust clients and a test world;
#                                     Editor only, never in a player
#
# Needs Rust (rustup) with the wasm32-unknown-unknown target:
#   rustup target add wasm32-unknown-unknown
#
# Close the Unity Editor first: it keeps the DLLs loaded once they have been used.

$ErrorActionPreference = 'Stop'
$server = $PSScriptRoot
$package = Join-Path $server '..\packages\starter-kit'
$plugins = Join-Path $package 'Runtime\Network\Plugins'
$testPlugins = Join-Path $package 'Tests\Editor\Plugins\x86_64'

Push-Location $server
try {
    cargo build -p lsk-plugin -p lsk-test-plugin --release
    if ($LASTEXITCODE -ne 0) { throw 'The Windows build failed.' }
    Copy-Item 'target\release\lsk_plugin.dll' (Join-Path $plugins 'x86_64\lsk_plugin.dll') -Force
    New-Item -ItemType Directory -Force $testPlugins | Out-Null
    Copy-Item 'target\release\lsk_test.dll' (Join-Path $testPlugins 'lsk_test.dll') -Force

    # A static library only: Unity's own toolchain links it, so no Emscripten is needed here.
    cargo rustc -p lsk-plugin --release --target wasm32-unknown-unknown --crate-type staticlib
    if ($LASTEXITCODE -ne 0) { throw 'The WebGL build failed.' }
    Copy-Item 'target\wasm32-unknown-unknown\release\liblsk_plugin.a' (Join-Path $plugins 'WebGL\liblsk_plugin.a') -Force
} finally {
    Pop-Location
}
Write-Host "Plugins copied to $plugins and $testPlugins"
