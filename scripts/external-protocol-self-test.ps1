[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.External.Protocol.SelfTest\AgentAccess.External.Protocol.SelfTest.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'External protocol self-tests failed.' }
} finally {
    Pop-Location
}
