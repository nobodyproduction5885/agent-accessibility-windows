[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot 'doctor.ps1')
Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'solution-v0.4-check.ps1')

    dotnet restore .\AgentAccess.sln
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }

    dotnet format .\AgentAccess.sln --verify-no-changes --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'solution format verification failed.' }

    dotnet build .\AgentAccess.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Release solution build failed.' }

    & (Join-Path $PSScriptRoot 'provider-package-check.ps1') -Configuration Release

    dotnet run --project .\src\AgentAccess.SelfTest\AgentAccess.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Foundation self-tests failed.' }
    dotnet run --project .\src\AgentAccess.Observation.SelfTest\AgentAccess.Observation.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Observation self-tests failed.' }
    dotnet run --project .\src\AgentAccess.Authorization.SelfTest\AgentAccess.Authorization.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Authorization self-tests failed.' }
    dotnet run --project .\src\AgentAccess.SecureApi.SurfaceSelfTest\AgentAccess.SecureApi.SurfaceSelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Secure API surface self-tests failed.' }
    dotnet run --project .\src\AgentAccess.ApprovalDesk.SelfTest\AgentAccess.ApprovalDesk.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Approval Desk WPF self-tests failed.' }

    & (Join-Path $PSScriptRoot 'provider-protocol-self-test.ps1')
    & (Join-Path $PSScriptRoot 'provider-supervisor-self-test.ps1')
    & (Join-Path $PSScriptRoot 'provider-runtime-self-test.ps1')
    & (Join-Path $PSScriptRoot 'developer-view-self-test.ps1')

    & (Join-Path $PSScriptRoot 'security-check.ps1')
    & (Join-Path $PSScriptRoot 'observation-security-check.ps1')
    & (Join-Path $PSScriptRoot 'authorization-security-check.ps1')
    & (Join-Path $PSScriptRoot 'provider-security-check.ps1')
    & (Join-Path $PSScriptRoot 'source-evidence-self-test.ps1')
    & (Join-Path $PSScriptRoot 'powershell-quality.ps1')

    git diff --check
    if ($LASTEXITCODE -ne 0) { throw 'git diff --check failed.' }

    Write-Host 'PASS repository v0.4 quality gate'
} finally {
    Remove-Item Env:AGENTACCESS_PROVIDER_FAULT_MODE -ErrorAction SilentlyContinue
    Pop-Location
}
