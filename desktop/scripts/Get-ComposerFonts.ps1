#requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Cache, [Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$fonts = (New-Item -ItemType Directory -Path (Join-Path $Cache 'fonts') -Force).FullName
$styles = Join-Path $fonts 'fonts.css'

if (-not (Test-Path -LiteralPath $styles)) {
    $satoshiUri = 'https://api.fontshare.com/v2/css?f[]=satoshi@400,500,700&display=swap'
    $satoshi = (Invoke-WebRequest $satoshiUri).Content
    $satoshiCss = foreach ($face in [regex]::Matches($satoshi, '@font-face\s*\{[^}]+\}')) {
        $weight = [regex]::Match($face.Value, 'font-weight:\s*(\d+)').Groups[1].Value
        $url = [regex]::Match($face.Value, "'(?<url>//cdn\.fontshare\.com/[^']+\.woff2)'").Groups['url'].Value
        if (-not $weight -or -not $url) { throw 'Fontshare changed the Satoshi stylesheet.' }
        $name = "satoshi-$weight.woff2"
        Invoke-WebRequest ("https:$url") -OutFile (Join-Path $fonts $name)
        "@font-face { font-family: 'Satoshi'; src: url('$name') format('woff2'); font-weight: $weight; font-display: swap; font-style: normal; }"
    }
    if (@($satoshiCss).Count -ne 3) { throw 'The Satoshi stylesheet does not contain the required three weights.' }
    $fontArchive = Join-Path $Cache 'satoshi.zip'
    if (-not (Test-Path -LiteralPath $fontArchive)) {
        Invoke-WebRequest 'https://api.fontshare.com/v2/fonts/download/satoshi' -OutFile $fontArchive
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($fontArchive)
    try {
        $license = $archive.Entries | Where-Object FullName -like '*/License/FFL.txt' | Select-Object -First 1
        if (-not $license) { throw 'Satoshi archive is missing its license.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($license, (Join-Path $fonts 'Satoshi-FFL.txt'), $true)
    }
    finally { $archive.Dispose() }

    $geist = (Invoke-WebRequest 'https://fonts.googleapis.com/css2?family=Geist+Mono:wght@500;600&display=swap' `
        -UserAgent 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36').Content
    $geistUrls = [regex]::Matches($geist, 'https://fonts\.gstatic\.com/[^)]+\.woff2').Value | Sort-Object -Unique
    if (-not $geistUrls) { throw 'Google Fonts did not return Geist Mono WOFF2 files.' }
    foreach ($url in $geistUrls) {
        $name = Split-Path $url -Leaf
        Invoke-WebRequest $url -OutFile (Join-Path $fonts $name)
        $geist = $geist.Replace($url, $name)
    }
    Invoke-WebRequest 'https://raw.githubusercontent.com/google/fonts/main/ofl/geistmono/OFL.txt' `
        -OutFile (Join-Path $fonts 'Geist-Mono-OFL.txt')

    @($satoshiCss, $geist) | Set-Content -LiteralPath $styles
}

New-Item -ItemType Directory -Path $Destination -Force | Out-Null
Copy-Item -Path (Join-Path $fonts '*') -Destination $Destination -Force
