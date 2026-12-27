[CmdletBinding()]
param(
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $arguments = @(
        'run',
        '--project',
        '.\src\AgentAccess.Authorization.SelfTest\AgentAccess.Authorization.SelfTest.csproj',
        '-c',
        'Release')
    if ($NoBuild) { $arguments += '--no-build' }
    dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        throw 'AgentAccess authorization self-tests failed.'
    }
} finally {
    Pop-Location
}
