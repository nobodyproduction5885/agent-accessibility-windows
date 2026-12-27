[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.SampleTarget\AgentAccess.SampleTarget.csproj
    if ($LASTEXITCODE -ne 0) { throw 'Sample target exited with a failure.' }
} finally {
    Pop-Location
}
