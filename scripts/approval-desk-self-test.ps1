[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AgentAccess.ApprovalDesk.SelfTest\AgentAccess.ApprovalDesk.SelfTest.csproj'
& dotnet run --project $project -c $Configuration --no-build
if ($LASTEXITCODE -ne 0) {
    throw 'AgentAccess Approval Desk self-tests failed.'
}
