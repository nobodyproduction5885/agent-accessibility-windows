[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$buildProperties = [xml](Get-Content -LiteralPath `
    (Join-Path $root 'Directory.Build.props') -Raw)
$versionPrefix = [string]$buildProperties.Project.PropertyGroup.VersionPrefix
$versionSuffix = [string]$buildProperties.Project.PropertyGroup.VersionSuffix
$buildVersion = if ([string]::IsNullOrWhiteSpace($versionSuffix)) {
    $versionPrefix
} else {
    "$versionPrefix-$versionSuffix"
}
$coreSource = Get-Content -LiteralPath `
    (Join-Path $root 'src\AgentAccess.Core\Models.cs') -Raw
$match = [regex]::Match(
    $coreSource,
    'public const string Product = "(?<version>[^"]+)";')
if (-not $match.Success) {
    throw 'AgentAccessVersion.Product is missing from the core contract.'
}

$coreVersion = $match.Groups['version'].Value
if ($buildVersion -ne '0.5.0-dev' -or $coreVersion -ne $buildVersion) {
    throw "v0.5 product version mismatch: build='$buildVersion', core='$coreVersion'."
}

Write-Host "PASS v0.5 build and core product versions agree at $buildVersion"
