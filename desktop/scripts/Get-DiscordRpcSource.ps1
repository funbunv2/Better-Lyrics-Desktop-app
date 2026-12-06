#requires -Version 7.4
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = 'https://github.com/Lachee/discord-rpc-csharp.git'
$revision = '933f22ff9b2417be04a7c71eca2de66ebd6d4ef7'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) '.cache/discord-rpc-csharp'

if (!(Test-Path -LiteralPath (Join-Path $source '.git'))) {
    git init --quiet $source
    git -C $source remote add origin $repository
}
if ((git -C $source remote get-url origin) -ne $repository) { throw 'Unexpected Discord RPC source repository.' }
if (git -C $source status --porcelain --untracked-files=no) { throw 'Move tracked edits out of the Discord RPC source cache.' }

$PSNativeCommandUseErrorActionPreference = $false
$current = git -C $source rev-parse --verify HEAD 2>$null
$PSNativeCommandUseErrorActionPreference = $true
if ($current -ne $revision) {
    git -C $source fetch --quiet --depth 1 origin $revision
    git -C $source checkout --quiet --detach $revision
}
