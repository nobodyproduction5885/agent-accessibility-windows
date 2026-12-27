[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot 'doctor.ps1')
Push-Location $root
try {
    dotnet restore .\AgentAccess.sln
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }

    dotnet format .\AgentAccess.sln --verify-no-changes --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'dotnet format verification failed.' }

    dotnet build .\AgentAccess.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }

    dotnet run --project .\src\AgentAccess.SelfTest\AgentAccess.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Dependency-free foundation self-tests failed.' }

    dotnet run --project .\src\AgentAccess.Observation.SelfTest\AgentAccess.Observation.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Dependency-free observation self-tests failed.' }

    & (Join-Path $PSScriptRoot 'security-check.ps1')
    Write-Host 'PASS repository quality gate'
} finally {
    Pop-Location
}
