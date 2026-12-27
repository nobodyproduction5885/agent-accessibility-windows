[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$required = @(
    'SECURITY.md',
    'SUPPORT.md',
    'CONTRIBUTING.md',
    'docs\LICENSE_DECISION.md',
    'docs\PUBLIC_TRANSITION_INVENTORY.md',
    'docs\SUPPORTED_WINDOWS_POLICY.md',
    'docs\RELEASE_OPERATIONS.md',
    'docs\PRODUCTION_SIGNING_POLICY.md',
    'docs\PRIVACY.md',
    'docs\PUBLIC_CI_SPEC.md',
    'docs\RELEASE_VERIFICATION.md')
foreach ($relative in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) {
        throw "Required public-readiness contract is missing: $relative"
    }
}

$combined = ($required | ForEach-Object {
    Get-Content -LiteralPath (Join-Path $root $_) -Raw
}) -join "`n"

foreach ($requiredText in @(
    'No license has been selected',
    'private',
    'production',
    'vulnerability',
    'supported Windows',
    'owner',
    'No product telemetry is authorized',
    'No public AgentAccess release exists',
    'No `.github/workflows` file may be added')) {
    if (-not $combined.Contains($requiredText, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Public-readiness documentation is missing required boundary text: $requiredText"
    }
}

foreach ($forbidden in @(
    'publicly available now',
    'production ready',
    'officially supported on all Windows versions',
    'guaranteed response time')) {
    if ($combined.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Public-readiness documentation makes an unauthorized claim: $forbidden"
    }
}

$workflowRoot = Join-Path $root '.github\workflows'
if (Test-Path -LiteralPath $workflowRoot) {
    if (@(Get-ChildItem -LiteralPath $workflowRoot -File -Recurse).Count -gt 0) {
        throw 'Hosted workflow files are not authorized while the repository remains private.'
    }
}

$licenseFiles = @(
    Get-ChildItem -LiteralPath $root -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^(LICENSE|COPYING)(\..*)?$' })
if ($licenseFiles.Count -ne 0) {
    throw 'A license file exists without the required explicit owner decision.'
}

Write-Host 'PASS public repository contracts remain preparatory, private, and nonproduction'
