[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AgentAccess.Evaluation.Matrix.SelfTest\AgentAccess.Evaluation.Matrix.SelfTest.csproj'
$output = & dotnet run --project $project -c Release --no-build 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "Matrix self-tests failed: $($output -join [Environment]::NewLine)"
}
$text = $output -join "`n"
$required = @(
    'resume rejects matrix plan content drift',
    'resume rejects sufficiency profile content drift',
    'matrix compare recomputes summaries from ledgers',
    'matrix comparison detects dimension regression',
    'matrix comparison preserves finding origin changes',
    'maximum attempts has explicit retry semantics',

    'fixed recipe catalog is exact and bounded',
    'strict matrix JSON rejects unknown duplicate and numeric enum',
    'matrix contracts expose no arbitrary activation data',
    'matrix plan rejects unknown recipe',
    'matrix plan rejects duplicate alias',
    'sufficiency profile rejects impossible thresholds',
    'three stable attempts produce sufficient evidence',
    'warmup attempts are excluded from sufficiency',
    'two evaluated plus one blocked attempt remain measurable',
    'one high score remains insufficient evidence',
    'unknown application identity remains insufficient',
    'drifting application identity remains insufficient',
    'score variance prevents sufficiency',
    'dimension variance prevents sufficiency',
    'cleanup failure blocks the matrix result',
    'critical finding prevents sufficiency',
    'stable clean evidence recommends no adapter',
    'persistent AgentAccess failure recommends correction',
    'persistent application evidence recommends semantic adapter',
    'stable legacy evidence recommends legacy adapter',
    'stable unsupported evidence recommends unsupported surface',
    'intermittent findings remain distinct',
    'finding code and origin pairs remain distinct and ordered',
    'matrix comparison detects regression',
    'matrix comparison detects improvement',
    'matrix comparison keeps below-threshold movement unchanged',
    'matrix comparison treats a new critical origin as regression',
    'matrix comparison classifies new and resolved findings',
    'matrix comparison rejects fingerprint drift',
    'matrix comparison rejects application set drift',
    'median calculation is deterministic',
    'even median rounds midpoint away from zero',
    'maximum bounded attempt aggregation is overflow safe',
    'attempt ledger rejects hash tampering',
    'resume rejects source binding conflict',
    'duplicate attempt identity is rejected',
    'summary validation rejects aggregate tampering',
    'unstable recommendations prevent sufficiency',
    'fallback candidate remains owner gated',
    'preexisting targets are never owned',
    'matrix evidence rejects forbidden existing attachment',
    'blocked attempt cannot claim completed lifecycle')
foreach ($name in $required) {
    if (-not $text.Contains("PASS $name", [StringComparison]::Ordinal)) {
        throw "Required matrix test did not execute: $name"
    }
}
Write-Host "PASS reproducible matrix and evidence-sufficiency self-tests: $($required.Count) checks"
