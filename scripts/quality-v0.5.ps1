[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot 'doctor.ps1')
Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'solution-v0.5-check.ps1')
    & (Join-Path $PSScriptRoot 'version-v0.5-check.ps1')

    dotnet restore .\AgentAccess.sln
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }

    dotnet format .\AgentAccess.sln --verify-no-changes --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'solution format verification failed.' }

    dotnet build .\AgentAccess.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Release solution build failed.' }

    & (Join-Path $PSScriptRoot 'provider-package-check.ps1') -Configuration Release
    & (Join-Path $PSScriptRoot 'external-package-check.ps1') -Configuration Release

    foreach ($project in @(
        '.\src\AgentAccess.SelfTest\AgentAccess.SelfTest.csproj',
        '.\src\AgentAccess.Observation.SelfTest\AgentAccess.Observation.SelfTest.csproj',
        '.\src\AgentAccess.Authorization.SelfTest\AgentAccess.Authorization.SelfTest.csproj',
        '.\src\AgentAccess.SecureApi.SurfaceSelfTest\AgentAccess.SecureApi.SurfaceSelfTest.csproj',
        '.\src\AgentAccess.ApprovalDesk.SelfTest\AgentAccess.ApprovalDesk.SelfTest.csproj')) {
        dotnet run --project $project -c Release --no-build
        if ($LASTEXITCODE -ne 0) { throw "Self-test project failed: $project" }
    }

    & (Join-Path $PSScriptRoot 'provider-protocol-self-test.ps1')
    & (Join-Path $PSScriptRoot 'provider-supervisor-self-test.ps1')
    & (Join-Path $PSScriptRoot 'provider-runtime-self-test.ps1')
    & (Join-Path $PSScriptRoot 'developer-view-self-test.ps1')
    & (Join-Path $PSScriptRoot 'external-protocol-self-test.ps1')
    & (Join-Path $PSScriptRoot 'external-server-self-test.ps1')
    & (Join-Path $PSScriptRoot 'mcp-self-test.ps1')

    & (Join-Path $PSScriptRoot 'security-check.ps1')
    & (Join-Path $PSScriptRoot 'observation-security-check.ps1')
    & (Join-Path $PSScriptRoot 'authorization-security-check.ps1')
    & (Join-Path $PSScriptRoot 'provider-security-check.ps1')
    & (Join-Path $PSScriptRoot 'external-security-check.ps1')
    & (Join-Path $PSScriptRoot 'source-evidence-self-test.ps1')
    & (Join-Path $PSScriptRoot 'external-source-evidence-self-test.ps1')
    & (Join-Path $PSScriptRoot 'powershell-quality.ps1')

    git diff --check
    if ($LASTEXITCODE -ne 0) { throw 'git diff --check failed.' }

    Write-Host 'PASS repository v0.5 quality gate'
} finally {
    Remove-Item Env:AGENTACCESS_PROVIDER_FAULT_MODE -ErrorAction SilentlyContinue
    foreach ($name in @(
        'AGENTACCESS_EXTERNAL_PIPE_ENABLED',
        'AGENTACCESS_EXTERNAL_PIPE_NAME',
        'AGENTACCESS_EXTERNAL_ENABLE_ACTIONS',
        'AGENTACCESS_EXTERNAL_MAX_CONNECTIONS',
        'AGENTACCESS_EXTERNAL_MAX_CONNECTIONS_PER_CLIENT',
        'AGENTACCESS_EXTERNAL_MAX_REQUESTS_PER_CONNECTION',
        'AGENTACCESS_EXTERNAL_MAX_FRAME_BYTES',
        'AGENTACCESS_EXTERNAL_MAX_RESPONSE_BYTES',
        'AGENTACCESS_EXTERNAL_REQUEST_TIMEOUT_SECONDS',
        'AGENTACCESS_EXTERNAL_IDLE_TIMEOUT_SECONDS',
        'AGENTACCESS_EXTERNAL_CONNECTION_LIFETIME_SECONDS',
        'AGENTACCESS_MCP_PIPE_NAME',
        'AGENTACCESS_MCP_CLIENT_ID',
        'AGENTACCESS_MCP_CLIENT_SECRET',
        'AGENTACCESS_MCP_SERVER_EXECUTABLE',
        'AGENTACCESS_MCP_SERVER_SHA256',
        'AGENTACCESS_MCP_ENABLE_ACTIONS',
        'AGENTACCESS_MCP_REQUEST_TIMEOUT_SECONDS')) {
        Remove-Item "Env:$name" -ErrorAction SilentlyContinue
    }
    Pop-Location
}
