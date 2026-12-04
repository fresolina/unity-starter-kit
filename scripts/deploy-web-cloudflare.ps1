# Uploads a web build to Cloudflare, with the headers Unity's compressed files need: to an R2 bucket, which takes
# files of any size a build has, or to a Pages project, which takes files of up to 25 MiB.
#
#   scripts\deploy-web-cloudflare.ps1 -Bucket unity-demo -Url https://demo.acurati.com
#   scripts\deploy-web-cloudflare.ps1 -Pages unity-demo -Url https://demo.acurati.com
#
#   -Bucket  upload to this R2 bucket
#   -Pages   deploy to this Pages project
#   -Path    the build's folder, the one with index.html (default: project-demo\Builds\Web)
#   -Prefix  R2 only: folder in the bucket, to keep several builds side by side (default: the bucket's root)
#   -Branch  Pages only: the project's production branch (default: main). Any other name makes a preview
#   -Url     the site's public address; if given, the compressed files' headers are checked there
#   -DryRun  only list what would be uploaded, and with which headers
#
# Needs Node.js; npx fetches Wrangler, Cloudflare's tool, the first time. Sign in once with: npx wrangler login
#
# R2, once per bucket:
#   npx wrangler r2 bucket create unity-demo
# then in the Cloudflare dashboard connect a custom domain to the bucket (R2 > the bucket > Settings), and so that
# a folder's address shows its page, add a rule under Rules > Transform Rules > Rewrite URL:
#   when      http.host eq "demo.acurati.com" and ends_with(http.request.uri.path, "/")
#   path to   (dynamic) concat(http.request.uri.path, "index.html")
# Files of earlier uploads that the new build no longer has stay in the bucket.
#
# Pages, once per project:
#   npx wrangler pages project create unity-demo --production-branch main
# then connect a custom domain to the project in the dashboard. A deployment replaces the whole site: to keep
# several builds side by side, put them in folders of one folder and give that with -Path, with an index.html in it.
# Cloudflare does not document precompressed files on Pages, so pass -Url the first time to see that the headers
# arrive. Build with Decompression Fallback: such a build still loads, more slowly, if they do not.

[CmdletBinding(DefaultParameterSetName = 'R2')]
param(
    [Parameter(Mandatory, ParameterSetName = 'R2')][string]$Bucket,
    [Parameter(Mandatory, ParameterSetName = 'Pages')][string]$Pages,
    [string]$Path = '',
    [Parameter(ParameterSetName = 'R2')][string]$Prefix = '',
    [Parameter(ParameterSetName = 'Pages')][string]$Branch = 'main',
    [string]$Url = '',
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
# Not a default in param(): Windows PowerShell leaves $PSScriptRoot empty there when started with -File.
if (-not $Path) { $Path = Join-Path $PSScriptRoot '..\project-demo\Builds\Web' }

$types = @{
    '.html' = 'text/html'; '.js' = 'application/javascript'; '.css' = 'text/css'; '.wasm' = 'application/wasm'
    '.json' = 'application/json'; '.webmanifest' = 'application/manifest+json'; '.png' = 'image/png'
    '.jpg' = 'image/jpeg'; '.svg' = 'image/svg+xml'; '.ico' = 'image/x-icon'
}

$root = (Resolve-Path $Path).Path.TrimEnd('\')
if (-not (Test-Path (Join-Path $root 'index.html'))) { throw "No index.html in ${root}: give the build's folder with -Path." }
$Prefix = $Prefix.Trim('/')
if ($Prefix) { $Prefix += '/' }

# index.html goes last, so a new page never asks for files that are not there yet.
$files = Get-ChildItem $root -Recurse -File | Sort-Object { $_.Name -eq 'index.html' }, FullName

$uploads = foreach ($file in $files) {
    $name = $file.Name
    $encoding = ''
    if ($file.Extension -in '.br', '.unityweb') {
        # With Decompression Fallback a Gzip build has the same names as a Brotli one. Gzip has a magic number.
        $stream = $file.OpenRead()
        try { $isGzip = $stream.ReadByte() -eq 0x1F -and $stream.ReadByte() -eq 0x8B }
        finally { $stream.Dispose() }
        $encoding = if ($isGzip) { 'gzip' } else { 'br' }
        $name = [IO.Path]::GetFileNameWithoutExtension($name)
    }
    $type = $types[[IO.Path]::GetExtension($name).ToLowerInvariant()]
    if (-not $type) { $type = 'application/octet-stream' }

    [pscustomobject]@{
        Key      = $Prefix + $file.FullName.Substring($root.Length + 1).Replace('\', '/')
        File     = $file.FullName
        Type     = $type
        Encoding = $encoding
        MiB      = [math]::Round($file.Length / 1MB, 1)
    }
}

$usePages = $PSCmdlet.ParameterSetName -eq 'Pages'
if ($usePages) {
    $large = @($uploads | Where-Object { (Get-Item -LiteralPath $_.File).Length -gt 25MB })
    if ($large) {
        $list = ($large | ForEach-Object { "  $($_.Key): $($_.MiB) MiB" }) -join "`n"
        throw "Pages takes files of up to 25 MiB. Make these smaller, or upload to R2 with -Bucket:`n$list"
    }
    if (@($uploads | Where-Object Encoding).Count -gt 100) { throw 'Pages takes up to 100 header rules: too many compressed files.' }
}

if ($DryRun) {
    $uploads | Format-Table Key, Type, Encoding, MiB -AutoSize
    return
}

if (-not (Get-Command npx.cmd -ErrorAction SilentlyContinue)) { throw 'Uploading needs Node.js.' }

if ($usePages) {
    # Pages reads the headers from a _headers file in the folder it deploys. It goes in a copy, not in the build.
    $stage = Join-Path ([IO.Path]::GetTempPath()) ("web-deploy-" + [guid]::NewGuid().ToString('N'))
    try {
        Copy-Item -LiteralPath $root -Destination $stage -Recurse
        $rules = foreach ($upload in $uploads | Where-Object Encoding) {
            '/' + (($upload.Key -split '/' | ForEach-Object { [uri]::EscapeDataString($_) }) -join '/')
            "  Content-Type: $($upload.Type)"
            "  Content-Encoding: $($upload.Encoding)"
        }
        if ($rules) {
            # Added to a _headers file the build may bring along. Without a byte order mark, which the first rule
            # would otherwise begin with.
            [IO.File]::AppendAllText((Join-Path $stage '_headers'), "`n" + ($rules -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
        }
        # Without --branch Wrangler takes the checked out git branch, and a feature branch would make a preview.
        & npx.cmd --yes wrangler pages deploy $stage --project-name $Pages --branch $Branch --commit-dirty=true
        if ($LASTEXITCODE -ne 0) { throw 'Deploying to Pages failed.' }
    }
    finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    }
}
else {
    foreach ($upload in $uploads) {
        Write-Host "Uploading $($upload.Key) ($($upload.MiB) MiB)"
        # no-cache keeps files cached but checks them again: Unity's file names stay the same from build to build.
        $arguments = @(
            '--yes', 'wrangler', 'r2', 'object', 'put', "$Bucket/$($upload.Key)", '--remote',
            '--file', $upload.File, '--content-type', $upload.Type, '--cache-control', 'no-cache'
        )
        if ($upload.Encoding) { $arguments += '--content-encoding', $upload.Encoding }
        & npx.cmd @arguments
        if ($LASTEXITCODE -ne 0) { throw "Uploading $($upload.Key) failed." }
    }
}

if (-not $Url) {
    Write-Host "Uploaded $(@($uploads).Count) files."
    return
}

Write-Host 'Checking headers'
$wrong = 0
foreach ($upload in $uploads | Where-Object Encoding) {
    $address = $Url.TrimEnd('/') + '/' + (($upload.Key -split '/' | ForEach-Object { [uri]::EscapeDataString($_) }) -join '/')
    $headers = (& curl.exe -sSI -H 'Accept-Encoding: br, gzip' $address) -join "`n"
    $ok = $headers -match '^HTTP/\S+ 200' -and
        $headers -match "(?im)^content-encoding:\s*$($upload.Encoding)\s*$" -and
        $headers -match "(?im)^content-type:\s*$([regex]::Escape($upload.Type))"
    if ($ok) { Write-Host "  ok    $address" }
    else {
        $wrong++
        Write-Host "  WRONG $address`n$headers"
    }
}
if ($wrong) { throw "$wrong file(s) are not served with the expected headers." }
Write-Host "Done: $($Url.TrimEnd('/'))/$($Prefix)index.html"
