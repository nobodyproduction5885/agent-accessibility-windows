[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$prefix = $props.SelectSingleNode('/Project/PropertyGroup/VersionPrefix')
$suffix = $props.SelectSingleNode('/Project/PropertyGroup/VersionSuffix')
if ($null -eq $prefix -or $prefix.InnerText -ne '0.9.0') {
    throw 'VersionPrefix must be exactly 0.9.0 for the v0.9 branch.'
}
if ($null -eq $suffix -or $suffix.InnerText -ne 'dev') {
    throw 'VersionSuffix must be exactly dev for the private v0.9 branch.'
}

$core = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Core\Models.cs') -Raw
if ($core -notmatch 'Product\s*=\s*"0\.9\.0-dev"') {
    throw 'AgentAccessVersion.Product must be 0.9.0-dev.'
}
$installation = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Installation.Contracts\InstallationContracts.cs') -Raw
if ($installation -notmatch 'ProductVersion\s*=\s*"0\.9\.0-dev"') {
    throw 'Installation contract ProductVersion must be 0.9.0-dev.'
}
$matrix = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Contracts\MatrixContracts.cs') -Raw
foreach ($marker in @(
    'public const string Schema = "1.1"',
    'public const string RecipeCatalog = "1.0"',
    'public const string SufficiencyProfile = "1.0"')) {
    if (-not $matrix.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Matrix contract version is missing: $marker"
    }
}
Write-Host 'PASS exact v0.9 product and matrix contract versions'
