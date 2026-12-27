[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project `
        .\src\AgentAccess.Provider.Supervisor.SelfTest\AgentAccess.Provider.Supervisor.SelfTest.csproj `
        -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Provider supervisor self-tests failed.' }
} finally {
    Pop-Location
}
