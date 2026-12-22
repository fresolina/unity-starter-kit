# Builds the libraries that Unity loads from Rust code, copies them to where they are committed, and has the record written
# of what they were built from (../README.md, "Libraries that are out of date").
#
# Each repository has a script of its own that says which, and calls this one in the folder of its cargo workspace: the
# kit's is ../build-plugin.ps1. What takes care is all here: no library is taken for one of code that it was not built from.

param(
    # The cargo package that makes the libraries, for Windows and for the web. Their record is libraries.txt in its folder,
    # and its test "libraries" checks that.
    [Parameter(Mandatory)][string]$Package,
    # Further packages with libraries, for Windows alone.
    [string[]]$WindowsPackages = @(),
    # Where the libraries are committed, each with the file name that cargo gives it: .dll for Windows, .a for the web.
    [Parameter(Mandatory)][string[]]$Libraries,
    # For the compiler, in the build for the web.
    [string[]]$WebFlags = @(),
    # Writes the record alone, for when cargo test asks for no more. It refuses when the libraries are out of date too.
    [switch]$RecordOnly
)

$ErrorActionPreference = 'Stop'
$windows = 'x86_64-pc-windows-msvc'
$web = 'wasm32-unknown-unknown'

function Invoke-Cargo([string]$What, [string[]]$Arguments) {
    cargo @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$What failed." }
}

$consoleEncoding = [Console]::OutputEncoding
try {
    if ($RecordOnly) {
        # Built as cargo test builds it, so there is nothing more to build.
        $env:LSK_RECORD = 'rewrite'
        Invoke-Cargo 'Writing the record' @('test', '-p', $Package, '--test', 'libraries')
        return
    }

    [Console]::OutputEncoding = [Text.Encoding]::UTF8 # cargo's
    $metadata = cargo metadata --format-version 1 | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'cargo metadata failed.' }
    # The crates in folders, where somebody may be changing them: the workspace's, and the kit's while that is taken from a folder too.
    $crates = $metadata.packages | Where-Object { !$_.source }
    $record = Join-Path (Split-Path ($crates | Where-Object name -eq $Package).manifest_path) 'libraries.txt'

    # Everything they are made of, each file with the time it was saved.
    function Get-Code {
        $files = @(Get-ChildItem -LiteralPath $metadata.workspace_root -File | Where-Object Name -match '\.toml$|^Cargo\.lock$')
        $files += $crates | ForEach-Object { Get-ChildItem -LiteralPath (Split-Path $_.manifest_path) } |
            Where-Object Name -notin 'tests', 'examples', 'benches', 'target', 'libraries.txt' | Get-ChildItem -Recurse -File
        $files | ForEach-Object { "$($_.FullName)|$($_.LastWriteTimeUtc.Ticks)" }
    }
    $codeBefore = Get-Code
    # The first file that has been saved, added or taken away since then.
    function Get-Change {
        (Compare-Object $codeBefore (Get-Code) | Select-Object -First 1 -ExpandProperty InputObject) -replace '\|\d+$'
    }

    # Named outright, so that cargo builds where this copies from, whatever CARGO_TARGET_DIR, CARGO_BUILD_TARGET or a config of cargo's say.
    $target = Join-Path $metadata.workspace_root 'target'
    $common = '--profile', 'library', '--target-dir', $target, '--target'
    # cargo goes by the times of files, and a changed one that was copied here can be older than the last build. So these crates are built anew.
    $names = $crates | ForEach-Object { '-p', $_.name }
    foreach ($platform in $windows, $web) { Invoke-Cargo 'Clearing the last build' (@('clean') + $common + $platform + $names) }

    # Rust writes the path of every source file into a library, for its messages, and those of crates start with the user's folder:
    # that becomes ~. (CARGO_ENCODED_RUSTFLAGS is RUSTFLAGS for paths that may have a space in them, with character 31 between two.)
    $flags = @("--remap-path-prefix=$env:USERPROFILE=~")
    # Without this the linker puts the time into a DLL, and the same code would give another one to commit each time.
    $windowsFlags = ($flags + '-Clink-arg=-Brepro') -join [char]31
    $env:CARGO_ENCODED_RUSTFLAGS = $windowsFlags
    Invoke-Cargo 'The build for Windows' (@('build') + $common + $windows + '-p' + $Package + ($WindowsPackages | ForEach-Object { '-p', $_ }))
    # A static library only: Unity's own toolchain links it, so no Emscripten is needed here.
    $env:CARGO_ENCODED_RUSTFLAGS = ($flags + $WebFlags) -join [char]31
    Invoke-Cargo 'The build for the web' (@('rustc') + $common + $web + '-p' + $Package + '--crate-type' + 'staticlib')

    # All or none, and only of the code as it is: anything else makes two different worlds.
    if ($change = Get-Change) { throw "Nothing was copied, because $change was changed during the build. Run this again." }
    foreach ($library in $Libraries) {
        try { if (Test-Path -LiteralPath $library) { [IO.File]::Open($library, 'Open', 'Write').Close() } }
        catch { throw "Nothing was copied, because a program has $library open. Close it and run this again." }
    }
    foreach ($library in $Libraries) {
        $platform = if ($library -like '*.a') { $web } else { $windows }
        Copy-Item -LiteralPath "$target\$platform\library\$(Split-Path $library -Leaf)" $library -Force
    }

    $env:LSK_RECORD = 'write'
    $env:CARGO_ENCODED_RUSTFLAGS = $windowsFlags
    Invoke-Cargo 'Writing the record' (@('test') + $common + $windows + '-p' + $Package + '--test' + 'libraries')
    if ($change = Get-Change) {
        Remove-Item -LiteralPath $record
        throw "The libraries were copied, but $change was changed before their record was written. So that is deleted. Run this again."
    }
    Write-Host "Commit these with the code:`n  $($Libraries + $record -join "`n  ")"
} finally {
    [Console]::OutputEncoding = $consoleEncoding
    Remove-Item Env:LSK_RECORD, Env:CARGO_ENCODED_RUSTFLAGS -ErrorAction SilentlyContinue
}
