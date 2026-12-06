#requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Cache, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$fonts = (New-Item -ItemType Directory -Path (Join-Path $Cache 'fonts-v2') -Force).FullName
$styles = Join-Path $fonts 'fonts.css'
$css = @()
# Fonts are cosmetic. An unavailable CDN must not prevent a Windows installer from building.
try {
    $archivePath = Join-Path $fonts 'satoshi.zip'
    Invoke-WebRequest 'https://api.fontshare.com/v2/fonts/download/satoshi' -OutFile $archivePath -TimeoutSec 25 -MaximumRetryCount 1
    $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
    try {
        $license = $archive.Entries | Where-Object { $_.Name -match '^(FFL|LICENSE|OFL)\.txt$' } | Select-Object -First 1
        if (-not $license) { throw 'Satoshi license not found in archive.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($license, (Join-Path $fonts 'Satoshi-FFL.txt'), $true)
        foreach ($weight in @{Regular=400;Medium=500;Bold=700}.GetEnumerator()) {
            $entry = $archive.Entries | Where-Object { $_.Name -ieq "Satoshi-$($weight.Key).woff2" } | Select-Object -First 1
            if (-not $entry) { $entry = $archive.Entries | Where-Object { $_.Name -ieq "Satoshi-$($weight.Key).ttf" } | Select-Object -First 1 }
            if (-not $entry) { Write-Warning "Missing Satoshi weight $($weight.Key); Windows fallback will be used."; continue }
            $name = $entry.Name
            $format = if ($name.EndsWith('.woff2')) { 'woff2' } else { 'truetype' }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $fonts $name), $true)
            $css += "@font-face { font-family: 'Satoshi'; src: url('$name') format('$format'); font-weight: $($weight.Value); font-display: swap; font-style: normal; }"
        }
    } finally { $archive.Dispose() }
} catch { Write-Warning "Satoshi unavailable; using the app's system font fallback. $_" }
finally { Remove-Item -LiteralPath (Join-Path $fonts 'satoshi.zip') -Force -ErrorAction SilentlyContinue }
try {
    $source = 'https://raw.githubusercontent.com/google/fonts/48177d4aa431916eb111dd0c75a44bda435a71af/ofl/geistmono'
    Invoke-WebRequest "$source/OFL.txt" -OutFile (Join-Path $fonts 'Geist-Mono-OFL.txt') -TimeoutSec 25 -MaximumRetryCount 1
    Invoke-WebRequest "$source/GeistMono%5Bwght%5D.ttf" -OutFile (Join-Path $fonts 'geist-mono-variable.ttf') -TimeoutSec 25 -MaximumRetryCount 1
    $css += "@font-face { font-family: 'Geist Mono'; src: url('geist-mono-variable.ttf') format('truetype'); font-weight: 100 900; font-display: swap; font-style: normal; }"
} catch { Write-Warning "Geist Mono unavailable; using system monospace. $_" }
Set-Content -LiteralPath $styles -Value ("/* Bundled desktop fonts */" + "`n" + ($css -join "`n"))
New-Item -ItemType Directory -Path $Destination -Force | Out-Null
Copy-Item -Path (Join-Path $fonts '*') -Destination $Destination -Force
