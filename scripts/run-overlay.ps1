[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.Overlay\AgentAccess.Overlay.csproj
    if ($LASTEXITCODE -ne 0) { throw 'Agent View exited with a failure.' }
} finally {
    Pop-Location
}
