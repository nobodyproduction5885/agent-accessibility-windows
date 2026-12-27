[CmdletBinding()]
param(
    [switch] $NoRestore
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot 'doctor.ps1')
Push-Location $root
try {
    if (-not $NoRestore) {
        dotnet restore .\AgentAccess.sln
        if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }
    }

    dotnet build .\AgentAccess.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
} finally {
    Pop-Location
}
