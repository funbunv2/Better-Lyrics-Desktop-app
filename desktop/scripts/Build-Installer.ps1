#requires -Version 7.4
[CmdletBinding()]
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.0.0')

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
$artifacts = (New-Item -ItemType Directory -Path (Join-Path $root 'artifacts') -Force).FullName
$publish = Join-Path $artifacts "win-x64-$Version"
$tools = Join-Path $root '.cache/tools'
$wix = Join-Path $tools 'wix.exe'
if (-not (Test-Path -LiteralPath $wix)) {
    dotnet tool install wix --version 6.0.2 --tool-path $tools
}

if (Test-Path -LiteralPath $publish) {
    $directory = Get-Item -LiteralPath $publish
    if (-not $directory.FullName.StartsWith($artifacts + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected publish directory: $publish"
    }
    Remove-Item -LiteralPath $directory.FullName -Recurse -Force
}

$project = Join-Path $root 'src/Composer.Desktop/Composer.Desktop.csproj'
$icon = Join-Path $root 'src/Composer.Desktop/Composer.ico'
dotnet publish $project -c Release -r win-x64 --self-contained -o $publish -p:Version=$Version
$updaterProject = Join-Path $root 'src/Composer.Updater/Composer.Updater.csproj'
$updaterOutput = Join-Path $artifacts "updater-$Version"
dotnet publish $updaterProject -c Release -r win-x64 --self-contained -o $updaterOutput -p:Version=$Version
Copy-Item -LiteralPath (Join-Path $updaterOutput 'ComposerUpdater.exe') -Destination $publish -Force
$installer = Join-Path $artifacts "BetterLyricsComposer-$Version-win-x64.msi"
& $wix build (Join-Path $root 'installer/Composer.wxs') -arch x64 -o $installer `
    -d "PublishDir=$publish" -d "Version=$Version" -d "IconPath=$icon"
$setupProject = Join-Path $root 'src/Composer.Setup/Composer.Setup.csproj'
$setupOutput = Join-Path $artifacts "setup-$Version"
$setupHash = Join-Path $artifacts "setup-$Version.sha256"
(Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash | Set-Content -LiteralPath $setupHash -NoNewline
dotnet publish $setupProject -c Release -r win-x64 --self-contained -o $setupOutput -p:Version=$Version "-p:SetupMsi=$installer" "-p:SetupHash=$setupHash"
$setup = Join-Path $artifacts "BetterLyricsComposer-$Version-Setup.exe"
Copy-Item -LiteralPath (Join-Path $setupOutput 'ComposerSetup.exe') -Destination $setup -Force
Write-Host $installer
Write-Host $setup
