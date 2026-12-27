[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Read-RepoFile([string] $RelativePath) {
    $path = Join-Path $root $RelativePath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required source file is missing: $RelativePath"
    }
    Get-Content -LiteralPath $path -Raw
}

$engine = Read-RepoFile 'src\AgentAccess.Installation\InstallationEngine.cs'
$engineTests = Read-RepoFile `
    'src\AgentAccess.Installation.SelfTest\InstallationEngineTests.cs'
$verifier = Read-RepoFile 'src\AgentAccess.Installation\PackageVerifier.cs'
$verifierTests = Read-RepoFile `
    'src\AgentAccess.Installation.SelfTest\PackageVerifierTests.cs'
$setup = Read-RepoFile 'src\AgentAccess.Setup\Program.cs'

if ($engine.Contains(
        'return string.Compare(l.PreRelease, r.PreRelease, StringComparison.Ordinal);',
        [StringComparison]::Ordinal)) {
    throw 'Semantic version comparison still orders the complete prerelease string lexically; numeric identifiers such as dev.10 and dev.2 require SemVer-aware comparison.'
}
$hasPrereleaseComparator =
    $engine.Contains('ComparePrereleaseIdentifier', [StringComparison]::Ordinal) -or
    $engine.Contains('ComparePreReleaseIdentifier', [StringComparison]::Ordinal)
if (-not $hasPrereleaseComparator) {
    throw 'Semantic version comparison is missing an explicit prerelease-identifier comparator.'
}
$hasDev2Coverage = $engineTests.Contains(
    '0.6.0-dev.2',
    [StringComparison]::Ordinal)
$hasDev10Coverage = $engineTests.Contains(
    '0.6.0-dev.10',
    [StringComparison]::Ordinal)
if (-not ($hasDev2Coverage -and $hasDev10Coverage)) {
    throw 'Installation regression coverage does not prove numeric prerelease ordering across dev.2 and dev.10.'
}

$enforcesMinimumProductVersion = $verifier.Contains(
    'signerPolicy.MinimumProductVersion',
    [StringComparison]::Ordinal)
$hasMinimumProductVersionFailure = $verifier.Contains(
    'INSTALLATION_PRODUCT_VERSION_BELOW_POLICY_MINIMUM',
    [StringComparison]::Ordinal)
if (-not ($enforcesMinimumProductVersion -and $hasMinimumProductVersionFailure)) {
    throw 'Package verification does not enforce the signer policy minimum product version.'
}
if (-not $verifierTests.Contains(
        'INSTALLATION_PRODUCT_VERSION_BELOW_POLICY_MINIMUM',
        [StringComparison]::Ordinal)) {
    throw 'Package-verifier regression coverage does not prove signer-policy minimum-version rejection.'
}

$hasObsoleteArgumentCatch = $setup.Contains(
    'catch (ArgumentException)',
    [StringComparison]::Ordinal)
$hasCredentialCatch = $setup.Contains(
    'catch (AgentAccessCredentialException)',
    [StringComparison]::Ordinal)
if ($hasObsoleteArgumentCatch -or -not $hasCredentialCatch) {
    throw 'Setup does not map an invalid purge credential target to the fixed installation argument contract.'
}

$hasVersionCleanup = $engine.Contains(
    'CleanupObsoleteVersions',
    [StringComparison]::Ordinal)
$hasVersionCleanupCoverage = $engineTests.Contains(
    'engine bounds retained versions',
    [StringComparison]::OrdinalIgnoreCase)
if (-not ($hasVersionCleanup -and $hasVersionCleanupCoverage)) {
    throw 'The installation lifecycle does not prove bounded removal of version directories that are no longer active or rollback-safe.'
}

$hasArchitectureFailure = $verifier.Contains(
    'INSTALLATION_ARCHITECTURE_MISMATCH',
    [StringComparison]::Ordinal)
$hasArchitectureCoverage = $verifierTests.Contains(
    'INSTALLATION_ARCHITECTURE_MISMATCH',
    [StringComparison]::Ordinal)
if (-not ($hasArchitectureFailure -and $hasArchitectureCoverage)) {
    throw 'Package verification does not prove rejection of a signed manifest for the wrong supported runtime architecture.'
}

if (-not $engineTests.Contains(
        'engine preserves prior active version when shortcut activation fails',
        [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Installation regression coverage does not prove that a post-staging shortcut/bootstrap failure cannot return failure after silently committing the candidate as active.'
}

Write-Host 'PASS post-acceptance v0.6 source review corrections and regressions'
