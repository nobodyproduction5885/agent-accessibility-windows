[CmdletBinding()]
param(
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $arguments = @(
        'run', '--project',
        '.\src\AgentAccess.Observation.SelfTest\AgentAccess.Observation.SelfTest.csproj',
        '-c', 'Release')
    if ($NoBuild) { $arguments += '--no-build' }
    dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw 'AgentAccess observation self-tests failed.' }
} finally {
    Pop-Location
}
