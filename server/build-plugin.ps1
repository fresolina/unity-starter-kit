# Builds the Unity plugins and copies them into the package, with a record of what they were built from.
#
#   lsk_plugin.dll        Windows x64   the demo's world (server/plugin): Editor and desktop players
#   liblsk_plugin.a       WebGL         the same, linked into the WebGL player
#   lsk_test.dll          Windows x64   the C# client's tests only (server/testplugin): the real
#                                       server, the reference Rust clients and a test world;
#                                       Editor only, never in a player
#   plugin/libraries.txt                the record: cargo test fails once the code is another
#
#   powershell -ExecutionPolicy Bypass -File build-plugin.ps1
#   powershell -ExecutionPolicy Bypass -File build-plugin.ps1 -RecordOnly     when cargo test asks for the record alone
#
# Commit all of it with the code. The Unity Editor may stay open, as it loads a copy of the world's library. But
# its network tests load lsk_test.dll itself: once they have run, this copies nothing until the Editor is closed.
#
# Needs Rust (rustup) with the wasm32-unknown-unknown target:
#   rustup target add wasm32-unknown-unknown

param([switch]$RecordOnly)

$ErrorActionPreference = 'Stop'
$package = Join-Path (Split-Path $PSScriptRoot) 'packages\starter-kit'

Push-Location $PSScriptRoot
try {
    & .\record\build-libraries.ps1 -RecordOnly:$RecordOnly -Package lsk-plugin -WindowsPackages lsk-test-plugin -Libraries @(
        "$package\Runtime\Network\Plugins\x86_64\lsk_plugin.dll"
        "$package\Runtime\Network\Plugins\WebGL\liblsk_plugin.a"
        "$package\Tests\Editor\Plugins\x86_64\lsk_test.dll"
    )
} finally {
    Pop-Location
}
