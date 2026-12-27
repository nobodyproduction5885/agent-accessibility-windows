[CmdletBinding()]
param(
    [string] $InstalledProductRoot
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) {
    throw 'External runtime acceptance requires Windows.'
}

$root = Split-Path -Parent $PSScriptRoot
$executable = Join-Path $root `
    'src/AgentAccess.External.Server.SelfTest/bin/Release/net10.0-windows/AgentAccess.External.Server.SelfTest.exe'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
    throw 'The Release external server self-test executable is missing. Run quality-v0.5.ps1 first.'
}

$overrideNames = @(
    'AGENTACCESS_ACCEPTANCE_SECURE_API_PATH',
    'AGENTACCESS_ACCEPTANCE_MCP_PATH',
    'AGENTACCESS_ACCEPTANCE_PROVIDER_WORKER_PATH'
)
$previous = @{}
foreach ($name in $overrideNames) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name)
}
try {
    if (-not [string]::IsNullOrWhiteSpace($InstalledProductRoot)) {
        $productRoot = [IO.Path]::GetFullPath($InstalledProductRoot)
        $activePath = Join-Path $productRoot 'active.json'
        if (-not (Test-Path -LiteralPath $activePath -PathType Leaf)) {
            throw 'The installed active-version record is unavailable.'
        }
        $active = Get-Content -LiteralPath $activePath -Raw |
            ConvertFrom-Json -AsHashtable -NoEnumerate
        if ($active.schemaVersion -ne '1.0' -or
            $active.productId -ne 'AgentAccess' -or
            $active.activeVersion -notmatch '^0\.(?:6|7|8)\.0-dev(?:\.[1-9][0-9]*)?$') {
            throw 'The installed active-version record is outside supported private acceptance.'
        }
        $versionRoot = Join-Path `
            $productRoot `
            "versions\$($active.activeVersion)"
        [Environment]::SetEnvironmentVariable(
            $overrideNames[0],
            (Join-Path $versionRoot 'payload\secure-host\AgentAccess.SecureApi.exe'))
        [Environment]::SetEnvironmentVariable(
            $overrideNames[1],
            (Join-Path $versionRoot 'payload\mcp\AgentAccess.Mcp.exe'))
        [Environment]::SetEnvironmentVariable(
            $overrideNames[2],
            (Join-Path $versionRoot 'payload\secure-host\AgentAccess.Provider.Worker.exe'))
    }

    # The first guarded native action is desktop-sensitive. Acquire a bounded
    # passive quiet window before launching the synthetic acceptance fixture;
    # do not retry any attempted action or relax per-action safety checks.
    & (Join-Path $PSScriptRoot 'provider-desktop-quiet.ps1')

    & $executable --runtime-acceptance
    if ($LASTEXITCODE -ne 0) {
        throw 'External pipe, evaluation, and MCP runtime acceptance failed.'
    }
}
finally {
    foreach ($name in $overrideNames) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name])
    }
}

if ([string]::IsNullOrWhiteSpace($InstalledProductRoot)) {
    Write-Host 'PASS external pipe, evaluation, and MCP runtime acceptance'
}
else {
    Write-Host 'PASS installed external pipe, source evaluation CLI, and MCP runtime acceptance'
}
