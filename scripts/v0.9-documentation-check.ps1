[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$required = @(
    'docs\ADR-0016-REPRODUCIBLE-APPLICATION-MATRIX.md',
    'docs\MATRIX_EVIDENCE_SUFFICIENCY.md',
    'docs\V09_IMPLEMENTATION_STATUS.md',
    'docs\CODEX_HANDOFF_V0.9.md')
foreach ($relative in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) {
        throw "Required v0.9 document is missing: $relative"
    }
}
$text = ($required | ForEach-Object {
    Get-Content -LiteralPath (Join-Path $root $_) -Raw
}) -join "`n"
foreach ($marker in @(
    'issue: #22',
    'agent/v0.9-reproducible-matrix',
    'three measured attempts',
    'pre-existing',
    'never terminated',
    'evidence sufficiency',
    'No adapter implementation',
    'No public')) {
    if (-not $text.Contains($marker, [StringComparison]::OrdinalIgnoreCase)) {
        throw "v0.9 documentation is missing required boundary text: $marker"
    }
}
foreach ($forbidden in @(
    'publicly available now',
    'production ready',
    'certified accessible',
    'adapter implemented',
    'fallback authorized')) {
    if ($text.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "v0.9 documentation makes an unauthorized claim: $forbidden"
    }
}
Write-Host 'PASS v0.9 reproducible-matrix documentation and non-authorization boundary'
