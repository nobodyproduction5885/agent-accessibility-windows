[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'v0.7-documentation-check.ps1')
& (Join-Path $PSScriptRoot 'public-readiness-check.ps1')
& (Join-Path $PSScriptRoot 'public-sanitization-check.ps1')
Write-Host 'PASS public repository contract self-test'
