[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$prefixNode = $props.SelectSingleNode('/Project/PropertyGroup/VersionPrefix')
$suffixNode = $props.SelectSingleNode('/Project/PropertyGroup/VersionSuffix')
if ($null -eq $prefixNode -or $prefixNode.InnerText -ne '0.6.0') {
    throw 'VersionPrefix must be exactly 0.6.0 for the v0.6 branch.'
}
if ($null -eq $suffixNode -or $suffixNode.InnerText -ne 'dev') {
    throw 'VersionSuffix must be exactly dev for the private v0.6 branch.'
}

$contractPath = Join-Path $root 'src\AgentAccess.Installation.Contracts\InstallationContracts.cs'
$contract = Get-Content -LiteralPath $contractPath -Raw
if ($contract -notmatch 'ProductVersion\s*=\s*"0\.6\.0-dev"') {
    throw 'Installation contract ProductVersion must be 0.6.0-dev.'
}
if ($contract -notmatch 'ManifestSchema\s*=\s*"1\.0"') {
    throw 'Installation manifest schema must remain explicitly versioned.'
}
$core = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Core\Models.cs') -Raw
if ($core -notmatch 'Product\s*=\s*"0\.6\.0-dev"') {
    throw 'AgentAccessVersion.Product must be 0.6.0-dev.'
}
Write-Host 'PASS exact v0.6 product and installation contract versions'
