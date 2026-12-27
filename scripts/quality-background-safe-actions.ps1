[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot 'background-action-safety-check.ps1')
& (Join-Path $PSScriptRoot 'action-worker-security-check.ps1')
& (Join-Path $PSScriptRoot 'quality-v0.9.ps1')
& (Join-Path $PSScriptRoot 'background-action-artifact-check.ps1')

Write-Host 'PASS background-safe semantic action hotfix gate plus complete retained v0.9 quality campaign'
