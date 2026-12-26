$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Write-Host '=== Building Android receiver ==='
& (Join-Path $root 'receiver\build_receiver.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host '=== Building Windows sender ==='
& (Join-Path $root 'sender\build_sender.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host 'All artifacts are in dist\.'
