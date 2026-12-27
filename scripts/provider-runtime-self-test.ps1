[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtimeProject = Join-Path $root 'src\AgentAccess.Provider.RuntimeSelfTest\AgentAccess.Provider.RuntimeSelfTest.csproj'
$faultWorker = Join-Path $root 'src\AgentAccess.Provider.FaultTarget\bin\Release\net10.0-windows\AgentAccess.Provider.Worker.exe'

Push-Location $root
try {
    # Fail fast on the worker boundary, desktop witness, replaced-target
    # negative case and multi-family semantic path before spending time on
    # the complete provider-runtime matrix.
    & (Join-Path $PSScriptRoot 'provider-runtime-preflight.ps1') -WaitForQuietDesktop

    dotnet run --project $runtimeProject -c Release --no-build -- $faultWorker
    if ($LASTEXITCODE -ne 0) { throw 'Provider runtime fault self-tests failed.' }
}
finally {
    Remove-Item Env:AGENTACCESS_PROVIDER_TEST_FILTER -ErrorAction SilentlyContinue
    Remove-Item Env:AGENTACCESS_PROVIDER_FAULT_MODE -ErrorAction SilentlyContinue
    Pop-Location
}
