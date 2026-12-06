#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidatePattern('^[0-9a-f]{40}$')][string]$Commit,
    [switch]$Force,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
$pin = Get-Content (Join-Path $root 'upstream/composer.json') -Raw | ConvertFrom-Json
$patch = Join-Path $root 'upstream/desktop.patch'
$fontsScript = Join-Path $PSScriptRoot 'Get-ComposerFonts.ps1'
$cache = (New-Item -ItemType Directory -Path (Join-Path $root '.cache') -Force).FullName
$source = Join-Path $cache 'composer'
$web = Join-Path $cache 'web'
$previous = Join-Path $cache 'web.previous'
$commitToBuild = $Commit ? $Commit : $pin.commit

function Remove-GeneratedDirectory([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $directory = Get-Item -LiteralPath $Path
    if (-not $directory.FullName.StartsWith($cache + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected build directory: $Path"
    }
    Remove-Item -LiteralPath $directory.FullName -Recurse -Force
}

$buildEnvironment = @{
    VITE_COMPOSER_DESKTOP = '1'
    VITE_VOCAL_MODEL_BASE_URL = $env:VITE_VOCAL_MODEL_BASE_URL ?? 'https://models.composer.dacubeking.com'
    VITE_ALIGNMENT_MODEL_MANIFEST_URL = $env:VITE_ALIGNMENT_MODEL_MANIFEST_URL
    VITE_UNISON_API_URL = $env:VITE_UNISON_API_URL
    VITE_COBALT_API_URL = $env:VITE_COBALT_API_URL
    VITE_TURNSTILE_SITEKEY = $env:VITE_TURNSTILE_SITEKEY
}
$ortLicense = Join-Path $root 'upstream/ONNXRuntime-LICENSE.txt'
$fingerprint = @($commitToBuild, (Get-FileHash $patch).Hash, (Get-FileHash $PSCommandPath).Hash,
    (Get-FileHash $fontsScript).Hash, (Get-FileHash $ortLicense).Hash)
foreach ($key in ($buildEnvironment.Keys | Sort-Object)) { $fingerprint += "$key=$($buildEnvironment[$key])" }
$stamp = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($fingerprint -join "`n")))

$lockPath = Join-Path $cache 'web.lock'
$lock = $null
$timeout = [DateTime]::UtcNow.AddMinutes(10)
do {
    try { $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] {
        if ([DateTime]::UtcNow -ge $timeout) { throw }
        Start-Sleep -Milliseconds 300
    }
} until ($lock)

try {
    $webStamp = Join-Path $web 'desktop-source.txt'
    if (-not $Force -and -not $Verify -and (Test-Path (Join-Path $web 'index.html')) -and
        (Test-Path $webStamp) -and (Get-Content $webStamp -TotalCount 1) -eq $stamp) {
        return
    }

    if (-not (Test-Path (Join-Path $source '.git'))) {
        git init --quiet $source
        git -C $source remote add origin $pin.repository
    }
    if ((git -C $source remote get-url origin) -ne $pin.repository) { throw "Unexpected Composer checkout at $source" }
    if (git -C $source status --porcelain --untracked-files=no) {
        throw "The managed checkout at $source has tracked edits. Move your changes out of the build cache before rebuilding."
    }
    $PSNativeCommandUseErrorActionPreference = $false
    git -C $source cat-file -e "$commitToBuild^{commit}" 2>$null
    $hasCommit = $LASTEXITCODE -eq 0
    $PSNativeCommandUseErrorActionPreference = $true
    if (-not $hasCommit) { git -C $source fetch --quiet --depth=1 origin $commitToBuild }
    git -C $source checkout --quiet --detach $commitToBuild
    git -C $source apply --check $patch
    git -C $source apply $patch

    $originalEnvironment = @{}
    foreach ($key in $buildEnvironment.Keys) {
        $originalEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $buildEnvironment[$key], 'Process')
    }
    Push-Location $source
    try {
        Write-Host "Building Better Lyrics Composer at $commitToBuild"
        corepack pnpm install --frozen-lockfile
        & $fontsScript -Cache $cache -Destination (Join-Path $source 'public/desktop-fonts')
        $ortPath = Join-Path $source 'public/desktop-ort'
        Remove-GeneratedDirectory $ortPath
        $ort = New-Item -ItemType Directory -Path $ortPath
        $ortDist = Join-Path $source 'node_modules/onnxruntime-web/dist'
        # ONNX Runtime chooses a loader at runtime based on the browser's supported features.
        $ortFiles = @(Get-ChildItem -LiteralPath $ortDist -File -Filter 'ort-wasm-*' |
            Where-Object Extension -In '.mjs', '.wasm')
        if ($ortFiles.Count -eq 0) { throw 'The pinned ONNX Runtime package contains no WASM runtime assets.' }
        foreach ($file in $ortFiles) {
            $partner = $file.Extension -eq '.mjs' ? '.wasm' : '.mjs'
            if (-not (Test-Path -LiteralPath (Join-Path $ortDist ($file.BaseName + $partner)) -PathType Leaf)) {
                throw "The pinned ONNX Runtime package is missing the matching asset for $($file.Name)."
            }
            Copy-Item -LiteralPath $file.FullName -Destination $ort.FullName
        }
        Copy-Item -LiteralPath $ortLicense -Destination (Join-Path $ort.FullName 'LICENSE.txt')
        corepack pnpm build
        corepack pnpm exec vitest run --project unit src/audio/separation/roformer/demix.test.ts src/audio/separation/roformer/quality-metrics.test.ts
        if ($Verify) {
            corepack pnpm jscpd
            corepack pnpm test:unit
            corepack pnpm test:component
        }
        $dist = Join-Path $source 'dist'
        if (-not (Test-Path (Join-Path $dist 'index.html')) -or
            -not ((Test-Path (Join-Path $dist 'preview-frame.html')) -or (Test-Path (Join-Path $dist 'preview-frame/index.html')))) {
            throw 'The upstream build did not produce the editor and preview entry points.'
        }
        Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination (Join-Path $dist 'LICENSE-Composer.txt')
        @($stamp, $commitToBuild, $pin.repository) | Set-Content -LiteralPath (Join-Path $dist 'desktop-source.txt')

        Remove-GeneratedDirectory $previous
        if (Test-Path -LiteralPath $web) { Move-Item -LiteralPath $web -Destination $previous }
        try { Move-Item -LiteralPath $dist -Destination $web }
        catch {
            if (Test-Path -LiteralPath $previous) { Move-Item -LiteralPath $previous -Destination $web }
            throw
        }
        Remove-GeneratedDirectory $previous
    }
    finally {
        Pop-Location
        foreach ($key in $originalEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($key, $originalEnvironment[$key], 'Process')
        }
        git -C $source apply --reverse $patch
    }
}
finally {
    $lock.Dispose()
}
