[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& dotnet run --project (Join-Path $root 'src\AgentAccess.Credentials.SelfTest\AgentAccess.Credentials.SelfTest.csproj') -c Release --no-build --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Credential self-tests failed with exit code $LASTEXITCODE."
}
