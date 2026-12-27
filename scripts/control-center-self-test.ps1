[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AgentAccess.ControlCenter.SelfTest\AgentAccess.ControlCenter.SelfTest.csproj'
& dotnet run --project $project -c $Configuration --no-build
if ($LASTEXITCODE -ne 0) {
    throw 'AgentAccess Control Center self-tests failed.'
}
