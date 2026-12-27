[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'AgentAccess.sln'
$src = Join-Path $root 'src'

$disk = @(Get-ChildItem -LiteralPath $src -Filter '*.csproj' -File -Recurse |
    ForEach-Object {
        [IO.Path]::GetRelativePath($root, $_.FullName).Replace('/', '\')
    } |
    Sort-Object -Unique)
$output = & dotnet sln $solution list 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "dotnet sln list failed: $($output -join [Environment]::NewLine)"
}
$solutionProjects = @($output |
    Where-Object { $_ -match '\.csproj\s*$' } |
    ForEach-Object { $_.Trim().Replace('/', '\') } |
    Sort-Object)
$duplicates = @($solutionProjects | Group-Object | Where-Object Count -ne 1)
if ($duplicates.Count -ne 0) {
    throw "Solution contains duplicate project paths: $($duplicates.Name -join ', ')"
}
$delta = @(Compare-Object -ReferenceObject $disk -DifferenceObject $solutionProjects)
if ($delta.Count -ne 0) {
    $details = $delta | ForEach-Object {
        $direction = if ($_.SideIndicator -eq '<=') {
            'missing from solution'
        }
        else {
            'missing from disk'
        }
        "$($_.InputObject) ($direction)"
    }
    throw "Solution/disk inventory mismatch: $($details -join '; ')"
}

$requiredNames = @(
    'AgentAccess.Installation.Contracts',
    'AgentAccess.Installation',
    'AgentAccess.Installation.Windows',
    'AgentAccess.Credentials',
    'AgentAccess.Credentials.Windows',
    'AgentAccess.Setup',
    'AgentAccess.Bootstrap',
    'AgentAccess.ControlCenter',
    'AgentAccess.Release',
    'AgentAccess.Installation.SelfTest',
    'AgentAccess.ControlCenter.SelfTest')
$solutionText = Get-Content -LiteralPath $solution -Raw
foreach ($name in $requiredNames) {
    $count = ([regex]::Matches(
        $solutionText,
        [regex]::Escape("= `"$name`""))).Count
    if ($count -ne 1) {
        throw "Project $name must appear exactly once in AgentAccess.sln; found $count."
    }
}

Write-Host "PASS exact v0.7 solution inventory: $($disk.Count) projects"
