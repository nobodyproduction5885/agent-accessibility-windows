[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.Overlay\AgentAccess.Overlay.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Developer Agent View exited with failure.' }
} finally {
    Pop-Location
}
