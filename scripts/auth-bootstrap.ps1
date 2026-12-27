[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Name,
    [string] $Store,
    [ValidateRange(1, 100000)]
    [int] $RequestsPerMinute = 600,
    [ValidateRange(1, 1000)]
    [int] $MaxConcurrentRequests = 16
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$arguments = @(
    'run',
    '--project',
    '.\src\AgentAccess.Admin\AgentAccess.Admin.csproj',
    '-c',
    'Release',
    '--',
    'bootstrap',
    '--name',
    $Name,
    '--rpm',
    $RequestsPerMinute,
    '--concurrency',
    $MaxConcurrentRequests)
if (-not [string]::IsNullOrWhiteSpace($Store)) {
    $arguments += @('--store', $Store)
}

Push-Location $root
try {
    dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        throw 'AgentAccess authorization bootstrap failed.'
    }
} finally {
    Pop-Location
}
