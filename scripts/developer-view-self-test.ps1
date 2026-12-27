[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project `
        .\src\AgentAccess.DeveloperView.SelfTest\AgentAccess.DeveloperView.SelfTest.csproj `
        -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Developer View semantic self-tests failed.' }

    dotnet run --project `
        .\src\AgentAccess.Overlay.SelfTest\AgentAccess.Overlay.SelfTest.csproj `
        -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Developer Agent View WPF self-tests failed.' }
} finally {
    Pop-Location
}
