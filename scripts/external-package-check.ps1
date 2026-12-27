[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$secureOutput = Join-Path $root "src\AgentAccess.SecureApi\bin\$Configuration\net10.0-windows"
$mcpOutput = Join-Path $root "src\AgentAccess.Mcp\bin\$Configuration\net10.0-windows"

foreach ($required in @(
    'AgentAccess.External.Server.dll',
    'AgentAccess.External.Protocol.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $secureOutput $required) -PathType Leaf)) {
        throw "Secure API package is missing external gateway dependency '$required'."
    }
}

foreach ($required in @(
    'AgentAccess.Mcp.exe',
    'AgentAccess.Mcp.dll',
    'AgentAccess.Mcp.deps.json',
    'AgentAccess.Mcp.runtimeconfig.json',
    'AgentAccess.External.Client.dll',
    'AgentAccess.External.Protocol.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $mcpOutput $required) -PathType Leaf)) {
        throw "MCP package is missing required artifact '$required'."
    }
}

$mcpDepsPath = Join-Path $mcpOutput 'AgentAccess.Mcp.deps.json'
$mcpDepsText = Get-Content -LiteralPath $mcpDepsPath -Raw
foreach ($dependency in @(
    'ModelContextProtocol',
    'AgentAccess.External.Client',
    'AgentAccess.External.Protocol')) {
    if ($mcpDepsText -notmatch [regex]::Escape($dependency)) {
        throw "MCP dependency manifest does not reference '$dependency'."
    }
}

$manifest = $mcpDepsText | ConvertFrom-Json -AsHashtable
$runtimeTarget = $manifest.targets[$manifest.runtimeTarget.name]
foreach ($libraryName in @($runtimeTarget.Keys)) {
    foreach ($runtimeAsset in @($runtimeTarget[$libraryName].runtime.Keys)) {
        $outputAsset = [System.IO.Path]::GetFileName($runtimeAsset)
        if ([string]::IsNullOrWhiteSpace($outputAsset) -or
            -not (Test-Path -LiteralPath (Join-Path $mcpOutput $outputAsset) -PathType Leaf)) {
            throw "MCP package is missing runtime asset '$runtimeAsset' from '$libraryName'."
        }
    }
}

foreach ($forbidden in @(
    'AgentAccess.Windows.dll',
    'AgentAccess.Api.dll',
    'AgentAccess.SecureApi.dll',
    'AgentAccess.Provider.Protocol.dll',
    'AgentAccess.Provider.Client.dll',
    'AgentAccess.Provider.Supervisor.dll',
    'AgentAccess.Provider.Worker.dll',
    'AgentAccess.Provider.FaultTarget.dll',
    'AgentAccess.External.Server.dll')) {
    if (Test-Path -LiteralPath (Join-Path $mcpOutput $forbidden)) {
        throw "Thin MCP package must not contain '$forbidden'."
    }
}

$unexpectedTests = @(Get-ChildItem -LiteralPath $secureOutput,$mcpOutput -Filter '*SelfTest*' -File -ErrorAction SilentlyContinue)
if ($unexpectedTests.Count -ne 0) {
    throw "Product packages must not contain self-test binaries: $($unexpectedTests.FullName -join ', ')"
}

Write-Host 'PASS external gateway and thin MCP dependency closures'
