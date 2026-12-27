[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$hosts = @(
    'AgentAccess.Api',
    'AgentAccess.SecureApi',
    'AgentAccess.Cli',
    'AgentAccess.Overlay')
$required = @(
    'AgentAccess.Action.Worker.exe',
    'AgentAccess.Action.Worker.dll',
    'AgentAccess.Action.Worker.deps.json',
    'AgentAccess.Action.Worker.runtimeconfig.json',
    'AgentAccess.Provider.Worker.exe',
    'AgentAccess.Provider.Worker.dll',
    'AgentAccess.Provider.Worker.deps.json',
    'AgentAccess.Provider.Worker.runtimeconfig.json',
    'AgentAccess.Core.dll',
    'AgentAccess.Observation.dll',
    'AgentAccess.Provider.Protocol.dll',
    'AgentAccess.State.dll',
    'AgentAccess.Windows.dll',
    'Interop.UIAutomationClient.dll')

foreach ($hostProject in $hosts) {
    $output = Join-Path $root "src\$hostProject\bin\$Configuration\net10.0-windows"
    foreach ($name in $required) {
        $path = Join-Path $output $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Host '$hostProject' is missing isolated provider artifact '$name'."
        }
    }

    $workerDepsPath = Join-Path $output 'AgentAccess.Provider.Worker.deps.json'
    $workerDeps = Get-Content -LiteralPath $workerDepsPath -Raw
    foreach ($dependency in @(
        'AgentAccess.Core',
        'AgentAccess.Observation',
        'AgentAccess.Provider.Protocol',
        'AgentAccess.State',
        'AgentAccess.Windows')) {
        if ($workerDeps -notmatch [regex]::Escape($dependency)) {
            throw "Worker dependency manifest beside '$hostProject' does not reference '$dependency'."
        }
    }

    $manifest = $workerDeps | ConvertFrom-Json -AsHashtable
    $runtimeTarget = $manifest.targets[$manifest.runtimeTarget.name]
    if (-not $manifest.libraries.ContainsKey('Interop.UIAutomationClient/10.19041.0')) {
        throw 'The isolated provider dependency manifest lost its exact interop version.'
    }
    foreach ($libraryName in @($runtimeTarget.Keys)) {
        foreach ($runtimeAsset in @($runtimeTarget[$libraryName].runtime.Keys)) {
            $assetPath = Join-Path $output ([IO.Path]::GetFileName($runtimeAsset))
            if (-not (Test-Path -LiteralPath $assetPath -PathType Leaf)) {
                throw "Host '$hostProject' is missing worker runtime dependency '$runtimeAsset' from '$libraryName'."
            }
        }
    }

    if (Test-Path -LiteralPath (Join-Path $output 'AgentAccess.Provider.FaultTarget.dll')) {
        throw "Host '$hostProject' must not package the synthetic provider fault target."
    }
}

Write-Host "PASS isolated provider worker dependency closure packaged with all $($hosts.Count) host surfaces"
