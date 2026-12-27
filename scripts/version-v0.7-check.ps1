[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$prefix = $props.SelectSingleNode('/Project/PropertyGroup/VersionPrefix')
$suffix = $props.SelectSingleNode('/Project/PropertyGroup/VersionSuffix')
if ($null -eq $prefix -or $prefix.InnerText -ne '0.7.0') {
    throw 'VersionPrefix must be exactly 0.7.0 for the v0.7 branch.'
}
if ($null -eq $suffix -or $suffix.InnerText -ne 'dev') {
    throw 'VersionSuffix must be exactly dev for the private v0.7 branch.'
}

$core = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Core\Models.cs') -Raw
if ($core -notmatch 'Product\s*=\s*"0\.7\.0-dev"') {
    throw 'AgentAccessVersion.Product must be 0.7.0-dev.'
}

$installation = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Installation.Contracts\InstallationContracts.cs') -Raw
if ($installation -notmatch 'ProductVersion\s*=\s*"0\.7\.0-dev"') {
    throw 'Installation contract ProductVersion must be 0.7.0-dev.'
}
if ($installation -notmatch 'ManifestSchema\s*=\s*"1\.0"') {
    throw 'Installation manifest schema must remain explicitly versioned.'
}

$releaseTrust = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Installation.Contracts\ReleaseTrustContracts.cs') -Raw
if ($releaseTrust -notmatch 'Schema\s*=\s*"1\.0"') {
    throw 'Release trust schema must remain explicitly versioned.'
}

Write-Host 'PASS exact v0.7 product, installation, and release-trust versions'
