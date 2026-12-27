[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$path = Join-Path $root 'Directory.Build.props'
$content = Get-Content -LiteralPath $path -Raw
$updated = $content
$updated = [regex]::Replace(
    $updated,
    '<VersionPrefix>[^<]+</VersionPrefix>',
    '<VersionPrefix>0.6.0</VersionPrefix>')
$updated = [regex]::Replace(
    $updated,
    '<VersionSuffix>[^<]+</VersionSuffix>',
    '<VersionSuffix>dev</VersionSuffix>')
if ($updated -notmatch '<VersionPrefix>0\.6\.0</VersionPrefix>' -or
    $updated -notmatch '<VersionSuffix>dev</VersionSuffix>') {
    throw 'Directory.Build.props does not contain the expected version elements.'
}
if ($updated -ne $content) {
    [IO.File]::WriteAllText(
        $path,
        $updated,
        [Text.UTF8Encoding]::new($false))
}
$corePath = Join-Path $root 'src\AgentAccess.Core\Models.cs'
$core = Get-Content -LiteralPath $corePath -Raw
$updatedCore = $core -replace `
    'public const string Product = "[^"]+";', `
    'public const string Product = "0.6.0-dev";'
if ($updatedCore -notmatch 'Product\s*=\s*"0\.6\.0-dev"') {
    throw 'AgentAccessVersion.Product could not be reconciled.'
}
if ($updatedCore -ne $core) {
    [IO.File]::WriteAllText(
        $corePath,
        $updatedCore,
        [Text.UTF8Encoding]::new($false))
}
Write-Host 'PASS v0.6 product version reconciled to 0.6.0-dev'
