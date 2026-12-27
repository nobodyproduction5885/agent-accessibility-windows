[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$setupPath = Join-Path $root 'src\AgentAccess.Setup\Program.cs'
if (-not (Test-Path -LiteralPath $setupPath -PathType Leaf)) {
    throw 'AgentAccess.Setup Program.cs is missing.'
}
$source = Get-Content -LiteralPath $setupPath -Raw

foreach ($required in @(
    'AgentAccessCredentialTargetPolicy',
    'ClientIdFromTarget',
    'catch (AgentAccessCredentialException)',
    'INSTALLATION_ARGUMENTS_INVALID',
    '--bundle',
    '--confirm-purge',
    '--credential-target')) {
    if (-not $source.Contains($required, [StringComparison]::Ordinal)) {
        throw "Setup fixed argument contract is missing: $required"
    }
}

foreach ($forbidden in @(
    'catch (ArgumentException)',
    '--package',
    '--product-root',
    '--state-root',
    '--trust-profile',
    '--delete-user-data')) {
    if ($source.Contains($forbidden, [StringComparison]::Ordinal)) {
        throw "Setup retains an obsolete or overbroad argument path: $forbidden"
    }
}

Write-Host 'PASS fixed Setup argument and credential-target contract'
