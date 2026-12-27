[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [long]$Handle,

    [string]$BaseUrl = 'http://127.0.0.1:8765'
)

$ErrorActionPreference = 'Stop'

if ($Handle -le 0) {
    throw '-Handle must be a positive native window handle.'
}

$observationArguments = @{
    Handle = $Handle
    BaseUrl = $BaseUrl
}

Write-Host 'Running read-only observation lifecycle smoke...'
$lifecycle = & (Join-Path $PSScriptRoot 'observation-smoke.ps1') @observationArguments

Write-Host 'Running action-registry isolation smoke...'
$isolation = & (Join-Path $PSScriptRoot 'observation-registry-isolation.ps1') @observationArguments

[pscustomobject]@{
    Handle = $Handle
    Lifecycle = $lifecycle
    RegistryIsolation = $isolation
    Passed = $true
    CompletedAtUtc = [DateTimeOffset]::UtcNow
}
