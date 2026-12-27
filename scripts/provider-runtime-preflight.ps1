[CmdletBinding()]
param(
    [switch] $WorkerOnly,
    [switch] $WaitForQuietDesktop
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtimeProject = Join-Path $root 'src\AgentAccess.Provider.RuntimeSelfTest\AgentAccess.Provider.RuntimeSelfTest.csproj'
$faultWorker = Join-Path $root 'src\AgentAccess.Provider.FaultTarget\bin\Release\net10.0-windows\AgentAccess.Provider.Worker.exe'
$actionFaultWorker = Join-Path $root 'src\AgentAccess.Action.FaultTarget\bin\Release\net10.0-windows\AgentAccess.Action.Worker.exe'
$filters = if ($WorkerOnly) {
    @('action worker bad-correlation preflight')
}
else {
    @(
        'action worker bad-correlation preflight',
        'background value preserves unrelated foreground',
        'background action rejects replaced target identity',
        'background toggle select expand and scroll preserve foreground')
}

Push-Location $root
try {
    dotnet build $runtimeProject -c Release --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw 'Provider runtime preflight build failed.'
    }

    foreach ($path in @($faultWorker, $actionFaultWorker)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Provider runtime preflight synthetic worker is missing: $path"
        }
    }

    if ($WaitForQuietDesktop) {
        & (Join-Path $PSScriptRoot 'provider-desktop-quiet.ps1')
    }

    foreach ($filter in $filters) {
        Write-Host "== provider runtime preflight: $filter =="
        [Environment]::SetEnvironmentVariable(
            'AGENTACCESS_PROVIDER_TEST_FILTER',
            $filter,
            'Process')
        dotnet run --project $runtimeProject -c Release --no-build -- $faultWorker
        if ($LASTEXITCODE -ne 0) {
            throw "Provider runtime preflight failed at '$filter'. Full provider runtime suite was not started."
        }
    }

    Write-Host "PASS provider runtime fail-fast preflight: $($filters.Count)/$($filters.Count) critical gates"
}
finally {
    Remove-Item Env:AGENTACCESS_PROVIDER_TEST_FILTER -ErrorAction SilentlyContinue
    Remove-Item Env:AGENTACCESS_PROVIDER_FAULT_MODE -ErrorAction SilentlyContinue
    Pop-Location
}
