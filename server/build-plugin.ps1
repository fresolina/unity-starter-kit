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
$server = $PSScriptRoot
$package = Join-Path (Split-Path $server) 'packages\starter-kit'
$libraries = [ordered]@{
    'target\library\lsk_plugin.dll' = Join-Path $package 'Runtime\Network\Plugins\x86_64\lsk_plugin.dll'
    'target\library\lsk_test.dll' = Join-Path $package 'Tests\Editor\Plugins\x86_64\lsk_test.dll'
    'target\wasm32-unknown-unknown\library\liblsk_plugin.a' = Join-Path $package 'Runtime\Network\Plugins\WebGL\liblsk_plugin.a'
}

function Invoke-Cargo([string]$What, [string[]]$Arguments) {
    cargo @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$What failed." }
}

Push-Location $server
try {
    if ($RecordOnly) {
        # It refuses when the libraries are out of date too. Built as cargo test builds it, so there is nothing more to build.
        $env:LSK_RECORD = 'rewrite'
        Invoke-Cargo 'Writing the record' @('test', '-p', 'lsk-plugin', '--test', 'libraries')
        return
    }

    # Rust writes the path of every source file into a library, for its messages, and those of crates start with the
    # user's folder: that becomes ~. (CARGO_ENCODED_RUSTFLAGS is RUSTFLAGS for paths that may have a space in them.)
    $env:CARGO_ENCODED_RUSTFLAGS = "--remap-path-prefix=$env:USERPROFILE=~"
    $start = Get-Date
    Invoke-Cargo 'The Windows build' @('build', '--profile', 'library', '-p', 'lsk-plugin', '-p', 'lsk-test-plugin')
    # A static library only: Unity's own toolchain links it, so no Emscripten is needed here.
    Invoke-Cargo 'The WebGL build' @('rustc', '--profile', 'library', '-p', 'lsk-plugin', '--target', 'wasm32-unknown-unknown', '--crate-type', 'staticlib')

    # All or none, and only of the code as it is: anything else makes two different worlds.
    $code = 'Cargo.toml', 'net\Cargo.toml', 'net\src', 'plugin\Cargo.toml', 'plugin\src', 'testplugin\Cargo.toml', 'testplugin\src'
    $changed = Get-ChildItem $code -Recurse -Include *.rs, *.toml | Where-Object LastWriteTime -gt $start
    if ($changed) { throw "Nothing was copied, because $(@($changed)[0].FullName) was changed during the build. Run this again." }
    foreach ($library in $libraries.Values) {
        try { if (Test-Path $library) { [IO.File]::Open($library, 'Open', 'Write').Close() } }
        catch { throw "Nothing was copied, because a program has $library open. Close it and run this again." }
    }
    foreach ($built in $libraries.Keys) { Copy-Item $built $libraries[$built] -Force }

    $env:LSK_RECORD = 'write'
    Invoke-Cargo 'Writing the record' @('test', '--profile', 'library', '-p', 'lsk-plugin', '--test', 'libraries')
    Write-Host "Commit the libraries in $package and the record $server\plugin\libraries.txt with the code."
} finally {
    Remove-Item Env:LSK_RECORD, Env:CARGO_ENCODED_RUSTFLAGS -ErrorAction SilentlyContinue
    Pop-Location
}
