[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& dotnet run --project (Join-Path $root 'src\AgentAccess.Onboarding.SelfTest\AgentAccess.Onboarding.SelfTest.csproj') -c Release --no-build --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Onboarding self-tests failed with exit code $LASTEXITCODE."
}
