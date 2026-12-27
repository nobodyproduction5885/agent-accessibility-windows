[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'doctor.ps1')

    dotnet restore AgentAccess.sln
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet restore failed with exit code $LASTEXITCODE."
    }

    dotnet format AgentAccess.sln --verify-no-changes --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet format verification failed with exit code $LASTEXITCODE."
    }

    dotnet build AgentAccess.sln --configuration Release --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw "Release build failed with exit code $LASTEXITCODE."
    }

    & (Join-Path $PSScriptRoot 'self-test.ps1')
    & (Join-Path $PSScriptRoot 'observation-self-test.ps1')
    & (Join-Path $PSScriptRoot 'security-check.ps1')
    & (Join-Path $PSScriptRoot 'observation-security-check.ps1')
}
finally {
    Pop-Location
}
