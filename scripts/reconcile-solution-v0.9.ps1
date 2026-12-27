[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'AgentAccess.sln'
$required = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') `
    -Filter '*.csproj' -File -Recurse |
    ForEach-Object {
        [IO.Path]::GetRelativePath($root, $_.FullName).Replace('/', '\')
    } |
    Sort-Object -Unique)

$output = & dotnet sln $solution list 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "dotnet sln list failed: $($output -join [Environment]::NewLine)"
}
$existing = @($output |
    Where-Object { $_ -match '\.csproj\s*$' } |
    ForEach-Object { $_.Trim().Replace('/', '\') })
foreach ($relative in $required) {
    $full = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "Required v0.9 project is missing: $relative"
    }
    if ($existing -notcontains $relative) {
        $result = & dotnet sln $solution add $full 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to add $relative to AgentAccess.sln: $($result -join [Environment]::NewLine)"
        }
        Write-Host "ADDED $relative"
    }
}
Write-Host 'PASS v0.9 solution reconciliation'
