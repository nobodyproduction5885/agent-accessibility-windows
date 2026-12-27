[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$paths = @(
    'src\AgentAccess.Evaluation.Contracts\MatrixContracts.cs',
    'schemas\matrix-plan.schema.json',
    'schemas\matrix-sufficiency-profile.schema.json',
    'schemas\matrix-attempt.schema.json',
    'schemas\matrix-ledger.schema.json',
    'schemas\matrix-application-summary.schema.json',
    'schemas\matrix-run-summary.schema.json',
    'schemas\matrix-comparison.schema.json',
    'examples\matrix-plan.json',
    'examples\matrix-sufficiency-profile.json',
    'examples\matrix-attempt.json',
    'examples\matrix-ledger.json',
    'examples\matrix-application-summary.json',
    'examples\matrix-run-summary.json',
    'examples\matrix-comparison.json',
    'src\AgentAccess.Evaluation.Matrix\MatrixReportFormatter.cs')
$text = ($paths | ForEach-Object {
    Get-Content -LiteralPath (Join-Path $root $_) -Raw
}) -join "`n"
foreach ($forbidden in @(
    'executablePath',
    'workingDirectory',
    'commandLine',
    'windowTitle',
    'processId',
    'userName',
    'machineName',
    'screenShot',
    'screenRecording',
    'ocrText',
    'coordinateX',
    'coordinateY',
    'credentialSecret')) {
    if ($text.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Matrix contract/example exposes forbidden raw evidence: $forbidden"
    }
}
$ignore = Get-Content -LiteralPath (Join-Path $root '.gitignore') -Raw
foreach ($pattern in @(
    'matrix-attempt-*.json',
    'matrix-summary-*.json',
    'matrix-comparison-*.json',
    'matrix-report-*.md')) {
    if (-not $ignore.Contains($pattern, [StringComparison]::Ordinal)) {
        throw "Matrix generated evidence exclusion is missing: $pattern"
    }
}
Write-Host 'PASS matrix contracts and examples exclude raw local/UI evidence'
