[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$prefix = $props.SelectSingleNode('/Project/PropertyGroup/VersionPrefix')
$suffix = $props.SelectSingleNode('/Project/PropertyGroup/VersionSuffix')
if ($null -eq $prefix -or $prefix.InnerText -ne '0.8.0') {
    throw 'VersionPrefix must be exactly 0.8.0 for the v0.8 branch.'
}
if ($null -eq $suffix -or $suffix.InnerText -ne 'dev') {
    throw 'VersionSuffix must be exactly dev for the private v0.8 branch.'
}

$core = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Core\Models.cs') -Raw
if ($core -notmatch 'Product\s*=\s*"0\.8\.0-dev"') {
    throw 'AgentAccessVersion.Product must be 0.8.0-dev.'
}

$installation = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Installation.Contracts\InstallationContracts.cs') -Raw
if ($installation -notmatch 'ProductVersion\s*=\s*"0\.8\.0-dev"') {
    throw 'Installation contract ProductVersion must be 0.8.0-dev.'
}
if ($installation -notmatch 'ManifestSchema\s*=\s*"1\.0"') {
    throw 'Installation manifest schema must remain explicitly versioned.'
}

$evaluation = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Contracts\EvaluationContracts.cs') -Raw
if ($evaluation -notmatch 'Schema\s*=\s*"1\.1"' -or
    $evaluation -notmatch 'WeightProfile\s*=\s*"1\.0"') {
    throw 'Evaluation contracts must retain explicit schema and weight-profile versions.'
}

Write-Host 'PASS exact v0.8 product, installation, and evaluation versions'
