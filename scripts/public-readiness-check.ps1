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
    'private, personal, noncommercial evaluation',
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
        throw 'Hosted workflow files are not authorized under the local validation policy.'
    }
}

$licenseFiles = @(
    Get-ChildItem -LiteralPath $root -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^(LICENSE|COPYING)(\..*)?$' })
if ($licenseFiles.Count -ne 1 -or $licenseFiles[0].Name -cne 'LICENSE') {
    throw 'Expected the single root LICENSE for the public source edition.'
}

$terms = Get-Content -LiteralPath $licenseFiles[0].FullName -Raw
if (-not $terms.StartsWith('Source-available evaluation terms') -or
    -not $terms.Contains('personal, noncommercial use')) {
    throw 'Reconcile the evaluation license and public documentation before continuing.'
}
Write-Host 'PASS public source documentation and local validation policy. Release qualification remains separate.'
