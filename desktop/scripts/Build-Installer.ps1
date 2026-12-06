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
$nativeGraphs = Join-Path $root '.cache/native-roformer'
if (Test-Path -LiteralPath (Join-Path $nativeGraphs 'manifest.json')) {
    Copy-Item -LiteralPath $nativeGraphs -Destination (Join-Path $publish 'native-roformer') -Recurse -Force
}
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
# Confirm the final published apphost has a real embedded icon resource (not just a managed WPF resource).
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SetupIconResource {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool EnumResourceNames(IntPtr module, IntPtr type, Callback callback, IntPtr param);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);
    delegate bool Callback(IntPtr module, IntPtr type, IntPtr name, IntPtr param);
    public static bool HasIcon(string path) {
        var module = LoadLibraryEx(path, IntPtr.Zero, 2);
        if (module == IntPtr.Zero) return false;
        try {
            bool found = false;
            EnumResourceNames(module, new IntPtr(14), (m,t,n,p) => { found = true; return false; }, IntPtr.Zero);
            return found;
        } finally { FreeLibrary(module); }
    }
}
'@
if (-not [SetupIconResource]::HasIcon($setup)) { throw 'The setup executable has no embedded icon group.' }
Write-Host $installer
Write-Host $setup
