[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AgentAccess.Overlay.SelfTest\AgentAccess.Overlay.SelfTest.csproj'
& dotnet run --project $project -c $Configuration --no-build
if ($LASTEXITCODE -ne 0) {
    throw 'AgentAccess overlay self-tests failed.'
}
