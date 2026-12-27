[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project `
        .\src\AgentAccess.Provider.Protocol.SelfTest\AgentAccess.Provider.Protocol.SelfTest.csproj `
        -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Provider protocol self-tests failed.' }
} finally {
    Pop-Location
}
