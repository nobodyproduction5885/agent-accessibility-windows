[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'AgentAccess.sln'
$projects = @(
    'src\AgentAccess.Provider.Protocol\AgentAccess.Provider.Protocol.csproj',
    'src\AgentAccess.Provider.Client\AgentAccess.Provider.Client.csproj',
    'src\AgentAccess.Provider.Supervisor\AgentAccess.Provider.Supervisor.csproj',
    'src\AgentAccess.Provider.Worker\AgentAccess.Provider.Worker.csproj',
    'src\AgentAccess.Provider.FaultTarget\AgentAccess.Provider.FaultTarget.csproj',
    'src\AgentAccess.Provider.Protocol.SelfTest\AgentAccess.Provider.Protocol.SelfTest.csproj',
    'src\AgentAccess.Provider.Supervisor.SelfTest\AgentAccess.Provider.Supervisor.SelfTest.csproj',
    'src\AgentAccess.Provider.RuntimeSelfTest\AgentAccess.Provider.RuntimeSelfTest.csproj',
    'src\AgentAccess.DeveloperView\AgentAccess.DeveloperView.csproj',
    'src\AgentAccess.DeveloperView.SelfTest\AgentAccess.DeveloperView.SelfTest.csproj',
    'src\AgentAccess.Overlay.SelfTest\AgentAccess.Overlay.SelfTest.csproj')

if (-not (Test-Path -LiteralPath $solution -PathType Leaf)) {
    throw "Solution is missing: $solution"
}

Push-Location $root
try {
    $listed = (& dotnet sln .\AgentAccess.sln list 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to list solution projects:`n$listed"
    }

    foreach ($project in $projects) {
        $normalized = $project.Replace('\', '/')
        $listedNormalized = $listed.Replace('\', '/')
        if ($listedNormalized -match [regex]::Escape($normalized)) {
            continue
        }

        & dotnet sln .\AgentAccess.sln add ".\$project"
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to add v0.4 project '$project' to AgentAccess.sln."
        }

        $listed += "`n$project"
    }

    & (Join-Path $PSScriptRoot 'solution-v0.4-check.ps1')
    Write-Host "PASS AgentAccess.sln reconciled with all $($projects.Count) v0.4 projects"
} finally {
    Pop-Location
}
