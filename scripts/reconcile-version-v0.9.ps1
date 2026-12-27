[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $root 'Directory.Build.props'
$props = Get-Content -LiteralPath $propsPath -Raw
$updated = [regex]::Replace(
    $props,
    '<VersionPrefix>[^<]+</VersionPrefix>',
    '<VersionPrefix>0.9.0</VersionPrefix>')
$updated = [regex]::Replace(
    $updated,
    '<VersionSuffix>[^<]+</VersionSuffix>',
    '<VersionSuffix>dev</VersionSuffix>')
if ($updated -notmatch '<VersionPrefix>0\.9\.0</VersionPrefix>' -or
    $updated -notmatch '<VersionSuffix>dev</VersionSuffix>') {
    throw 'Directory.Build.props does not contain the expected version elements.'
}
if ($updated -ne $props) {
    [IO.File]::WriteAllText(
        $propsPath,
        $updated,
        [Text.UTF8Encoding]::new($false))
}

$targets = @(
    [ordered]@{
        Path = 'src\AgentAccess.Core\Models.cs'
        Pattern = 'public const string Product = "[^"]+";'
        Replacement = 'public const string Product = "0.9.0-dev";'
        Verify = 'Product\s*=\s*"0\.9\.0-dev"'
    },
    [ordered]@{
        Path = 'src\AgentAccess.Installation.Contracts\InstallationContracts.cs'
        Pattern = 'public const string ProductVersion = "[^"]+";'
        Replacement = 'public const string ProductVersion = "0.9.0-dev";'
        Verify = 'ProductVersion\s*=\s*"0\.9\.0-dev"'
    })
foreach ($target in $targets) {
    $path = Join-Path $root $target.Path
    $content = Get-Content -LiteralPath $path -Raw
    $next = [regex]::Replace(
        $content,
        $target.Pattern,
        $target.Replacement,
        [Text.RegularExpressions.RegexOptions]::CultureInvariant)
    if ($next -notmatch $target.Verify) {
        throw "Product version could not be reconciled: $($target.Path)"
    }
    if ($next -ne $content) {
        [IO.File]::WriteAllText(
            $path,
            $next,
            [Text.UTF8Encoding]::new($false))
    }
}

Write-Host 'PASS v0.9 product version reconciled to 0.9.0-dev'
