[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.External.Server.SelfTest\AgentAccess.External.Server.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'External server self-tests failed.' }
} finally {
    Pop-Location
}
