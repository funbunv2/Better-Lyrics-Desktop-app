#requires -Version 7.4
[CmdletBinding()]
param([ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9./_-]*$')][string]$Ref = 'HEAD', [switch]$Verify)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$pinPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'upstream/composer.json'
$pin = Get-Content $pinPath -Raw | ConvertFrom-Json

if ($Ref -match '^[0-9a-f]{40}$') {
    $commit = $Ref
}
else {
    $refs = @(git ls-remote --exit-code $pin.repository $Ref "${Ref}^{}")
    $peeled = $refs | Where-Object { $_ -match '\^\{\}$' } | Select-Object -First 1
    $commit = ($peeled ?? $refs[0]).Split("`t")[0]
    if ($refs.Count -gt 1 -and -not ($refs.Count -eq 2 -and $peeled)) { throw "Use an unambiguous ref or full commit SHA: $Ref" }
    if ($commit -notmatch '^[0-9a-f]{40}$') { throw "Could not resolve $Ref to a commit SHA." }
}

& (Join-Path $PSScriptRoot 'Build-Web.ps1') -Commit $commit -Verify:$Verify
$pin.commit = $commit
$pin | ConvertTo-Json | Set-Content -LiteralPath $pinPath
Write-Host "Composer is pinned to $commit. Rebuild the solution to copy the new editor into the app."
