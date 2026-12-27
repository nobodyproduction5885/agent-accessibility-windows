[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& dotnet run --project (Join-Path $root 'src\AgentAccess.Credentials.RuntimeSelfTest\AgentAccess.Credentials.RuntimeSelfTest.csproj') -c Release --no-build --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Native Credential Manager acceptance failed with exit code $LASTEXITCODE."
}
