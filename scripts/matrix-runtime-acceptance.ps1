[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AgentAccess.Evaluation.Matrix.Windows.SelfTest\AgentAccess.Evaluation.Matrix.Windows.SelfTest.csproj'
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw 'MATRIX_RUNTIME_ACCEPTANCE_NOT_IMPLEMENTED: the fixed Windows matrix orchestrator and acceptance project are still required.'
}
$output = & dotnet run --project $project -c Release --no-build 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "Matrix runtime acceptance failed: $($output -join [Environment]::NewLine)"
}
$text = $output -join "`n"
foreach ($name in @(
    'matrix evaluation is bound to activated window',
    'shared-host cleanup preserves concurrent unrelated window',
    'owned process termination settlement is bounded',
    'matrix fixed activation catalog',
    'matrix owns only launched targets',
    'matrix preserves preexisting targets',
    'matrix three-attempt SampleTarget',
    'matrix read-only application matrix',
    'matrix zero runtime residue')) {
    if (-not $text.Contains("PASS $name", [StringComparison]::Ordinal)) {
        throw "Required matrix runtime journey did not execute: $name"
    }
}
Write-Host 'PASS fixed Windows matrix orchestration and cleanup acceptance'
