[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$required = @(
    'src\AgentAccess.Evaluation.Contracts\MatrixContracts.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixAttemptIntegrity.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixSufficiencyEvaluator.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixSummaryComparer.cs',
    'src\AgentAccess.Evaluation.Matrix.Windows\FixedMatrixTargetActivator.cs',
    'src\AgentAccess.Evaluation.Matrix.Windows\MatrixRunOrchestrator.cs',
    'src\AgentAccess.Evaluation.Cli\EvaluationLiveRunner.cs',
    'src\AgentAccess.Evaluation.Cli\MatrixCli.cs',
    'src\AgentAccess.Evaluation.Matrix.SelfTest\Program.cs',
    'src\AgentAccess.Evaluation.Matrix.Windows.SelfTest\Program.cs',
    'docs\V09_FINAL_REVIEW_GATE.md')

foreach ($relative in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) {
        throw "Required v0.9 final-review source is missing: $relative"
    }
}

$contracts = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Contracts\MatrixContracts.cs') -Raw
$integrity = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Matrix\MatrixAttemptIntegrity.cs') -Raw
$comparer = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Matrix\MatrixSummaryComparer.cs') -Raw
$activator = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Matrix.Windows\FixedMatrixTargetActivator.cs') -Raw
$orchestrator = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Matrix.Windows\MatrixRunOrchestrator.cs') -Raw
$liveRunner = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Cli\EvaluationLiveRunner.cs') -Raw
$matrixCli = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Cli\MatrixCli.cs') -Raw
$tests = @(
    (Get-Content -LiteralPath (
        Join-Path $root 'src\AgentAccess.Evaluation.Matrix.SelfTest\Program.cs') -Raw),
    (Get-Content -LiteralPath (
        Join-Path $root 'src\AgentAccess.Evaluation.Matrix.Windows.SelfTest\Program.cs') -Raw)
) -join "`n"

foreach ($marker in @('MatrixPlanHash', 'SufficiencyProfileHash')) {
    if (-not $contracts.Contains($marker, [StringComparison]::Ordinal) -and
        -not $integrity.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Matrix resume does not bind the complete canonical content: $marker"
    }
}

if ($orchestrator -match '(?s)public\s+delegate\s+Task<MatrixAttemptEvaluation>\s+MatrixAttemptEvaluator\s*\(\s*MatrixApplicationRecipe\s+recipe,\s*string\s+evaluationRunId,\s*CancellationToken') {
    throw 'MatrixAttemptEvaluator still lacks an exact activated-target binding.'
}

$targetBindingMarkers = @(
    'MatrixEvaluationTarget',
    'MatrixTargetBinding',
    'ExactTargetBinding')
if (-not ($targetBindingMarkers | Where-Object {
        $orchestrator.Contains($_, [StringComparison]::Ordinal) -or
            $liveRunner.Contains($_, [StringComparison]::Ordinal)
    })) {
    throw 'Matrix activation and evaluation still lack one explicit internal exact-target binding.'
}

$sharedCorrelationMarkers = @(
    'SharedWindowCorrelation',
    'OwnedWindowIdentity',
    'ExactWindowBinding')
if (-not ($sharedCorrelationMarkers | Where-Object {
        $activator.Contains($_, [StringComparison]::Ordinal)
    })) {
    throw 'Shared-host activation lacks an explicit recipe-correlated window identity.'
}

if (-not $contracts.Contains('MatrixDimensionComparison', [StringComparison]::Ordinal)) {
    throw 'Matrix comparison lacks dimension-level movement records.'
}
if (-not ($contracts.Contains('MatrixFindingIdentity', [StringComparison]::Ordinal) -or
    $contracts.Contains('MatrixFindingComparison', [StringComparison]::Ordinal))) {
    throw 'Matrix comparison lacks finding identity that preserves origin.'
}

if ($contracts.Contains('MaximumAttempts', [StringComparison]::Ordinal) -and
    -not $orchestrator.Contains(
        'application.MaximumAttempts',
        [StringComparison]::Ordinal)) {
    throw 'MaximumAttempts remains an inactive contract without explicit retry semantics.'
}

if ($activator -match '(?s)Kill\(entireProcessTree:\s*true\);.{0,300}WaitForExitAsync\(\)') {
    throw 'Forced process termination still waits without a bounded settlement deadline.'
}

$compareIndex = $matrixCli.IndexOf(
    'private static async Task<int> CompareAsync',
    [StringComparison]::Ordinal)
if ($compareIndex -lt 0) {
    throw 'The matrix compare command is missing.'
}
$compareSection = $matrixCli.Substring($compareIndex)
if (-not ($compareSection.Contains(
        'MatrixAttemptLedger',
        [StringComparison]::Ordinal) -or
    $compareSection.Contains(
        'MatrixEvidenceBundle',
        [StringComparison]::Ordinal))) {
    throw 'matrix-compare still trusts standalone summaries instead of bound attempt evidence.'
}

$requiredTests = @(
    'matrix evaluation is bound to activated window',
    'shared-host cleanup preserves concurrent unrelated window',
    'resume rejects matrix plan content drift',
    'resume rejects sufficiency profile content drift',
    'matrix compare recomputes summaries from ledgers',
    'matrix comparison detects dimension regression',
    'matrix comparison preserves finding origin changes',
    'maximum attempts has explicit retry semantics',
    'owned process termination settlement is bounded')

foreach ($name in $requiredTests) {
    if (-not $tests.Contains($name, [StringComparison]::Ordinal)) {
        throw "Required v0.9 final-review regression is missing: $name"
    }
}

Write-Host 'PASS v0.9 exact target, shared ownership, plan/profile provenance, ledger-derived comparison, dimension/origin regression, retry, and bounded-cleanup source boundary'
