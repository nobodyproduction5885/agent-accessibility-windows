[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $root 'AgentAccess.sln'
$sourceRoot = Join-Path $root 'src'

if (-not (Test-Path -LiteralPath $solutionPath -PathType Leaf)) {
    throw "Solution is missing: $solutionPath"
}
if (-not (Test-Path -LiteralPath $sourceRoot -PathType Container)) {
    throw "Source directory is missing: $sourceRoot"
}

$solution = Get-Content -LiteralPath $solutionPath -Raw
$projectPattern = 'Project\("(?<type>\{[^"}]+\})"\)\s*=\s*"(?<name>[^"]+)",\s*"(?<path>[^"]+\.csproj)",\s*"(?<guid>\{[^"}]+\})"'
$entries = @([regex]::Matches(
    $solution,
    $projectPattern,
    [Text.RegularExpressions.RegexOptions]::IgnoreCase) | ForEach-Object {
        [pscustomobject]@{
            Name = $_.Groups['name'].Value
            Path = $_.Groups['path'].Value.Replace('\', '/')
            Guid = $_.Groups['guid'].Value.ToUpperInvariant()
        }
    })
if ($entries.Count -eq 0) { throw 'AgentAccess.sln did not contain any C# projects.' }

foreach ($property in @('Name', 'Path', 'Guid')) {
    $duplicates = @($entries | Group-Object -Property $property | Where-Object Count -gt 1)
    if ($duplicates.Count -ne 0) {
        throw "AgentAccess.sln contains duplicate project $property values: $($duplicates.Name -join ', ')"
    }
}

$solutionPaths = @($entries.Path | Sort-Object)
$diskPaths = @(Get-ChildItem -LiteralPath $sourceRoot -Filter '*.csproj' -File -Recurse |
    ForEach-Object {
        [IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/')
    } | Sort-Object)
$missingFromSolution = @($diskPaths | Where-Object { $_ -notin $solutionPaths })
$missingOnDisk = @($solutionPaths | Where-Object { $_ -notin $diskPaths })
if ($missingFromSolution.Count -ne 0 -or $missingOnDisk.Count -ne 0) {
    $details = @()
    if ($missingFromSolution.Count -ne 0) {
        $details += "missing from solution: $($missingFromSolution -join ', ')"
    }
    if ($missingOnDisk.Count -ne 0) {
        $details += "registered but missing on disk: $($missingOnDisk -join ', ')"
    }
    throw "AgentAccess.sln project inventory drifted ($($details -join '; '))."
}

$configurations = @(
    'Debug|Any CPU.ActiveCfg',
    'Debug|Any CPU.Build.0',
    'Release|Any CPU.ActiveCfg',
    'Release|Any CPU.Build.0')
foreach ($entry in $entries) {
    foreach ($configuration in $configurations) {
        $pattern = [regex]::Escape("$($entry.Guid).$configuration")
        $count = [regex]::Matches(
            $solution,
            $pattern,
            [Text.RegularExpressions.RegexOptions]::IgnoreCase).Count
        if ($count -ne 1) {
            throw "Project '$($entry.Name)' must contain exactly one '$configuration' entry; found $count."
        }
    }
}

$requiredV05 = @(
    'src/AgentAccess.External.Protocol/AgentAccess.External.Protocol.csproj',
    'src/AgentAccess.External.Client/AgentAccess.External.Client.csproj',
    'src/AgentAccess.External.Server/AgentAccess.External.Server.csproj',
    'src/AgentAccess.Mcp/AgentAccess.Mcp.csproj',
    'src/AgentAccess.External.Protocol.SelfTest/AgentAccess.External.Protocol.SelfTest.csproj',
    'src/AgentAccess.External.Server.SelfTest/AgentAccess.External.Server.SelfTest.csproj',
    'src/AgentAccess.Mcp.SelfTest/AgentAccess.Mcp.SelfTest.csproj')
foreach ($path in $requiredV05) {
    if ($path -notin $solutionPaths) {
        throw "Required v0.5 project is missing from AgentAccess.sln: $path"
    }
}

Write-Host "PASS AgentAccess.sln exactly registers all $($entries.Count) source projects, including the v0.5 gateway and MCP graph"
