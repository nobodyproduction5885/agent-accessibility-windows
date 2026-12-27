[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$required = @(
    'src\AgentAccess.Evaluation.Contracts\MatrixContracts.cs',
    'src\AgentAccess.Evaluation.Contracts\MatrixValidators.cs',
    'src\AgentAccess.Evaluation.Matrix\AgentAccess.Evaluation.Matrix.csproj',
    'src\AgentAccess.Evaluation.Matrix\FixedMatrixRecipeCatalog.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixSufficiencyEvaluator.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixSummaryComparer.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixAttemptIntegrity.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixReportValidator.cs',
    'src\AgentAccess.Evaluation.Matrix\MatrixReportFormatter.cs',
    'src\AgentAccess.Evaluation.Matrix.SelfTest\AgentAccess.Evaluation.Matrix.SelfTest.csproj',
    'src\AgentAccess.Evaluation.Matrix.SelfTest\Program.cs',
    'src\AgentAccess.Evaluation.Matrix.Windows\AgentAccess.Evaluation.Matrix.Windows.csproj',
    'src\AgentAccess.Evaluation.Matrix.Windows\FixedMatrixTargetActivator.cs',
    'src\AgentAccess.Evaluation.Matrix.Windows\MatrixRunOrchestrator.cs',
    'src\AgentAccess.Evaluation.Matrix.Windows.SelfTest\AgentAccess.Evaluation.Matrix.Windows.SelfTest.csproj',
    'src\AgentAccess.Evaluation.Matrix.Windows.SelfTest\Program.cs',
    'src\AgentAccess.Evaluation.Cli\MatrixCli.cs',
    'src\AgentAccess.Evaluation.Cli\EvaluationCliFiles.cs')
foreach ($relative in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) {
        throw "Required matrix source is missing: $relative"
    }
}

$contracts = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Contracts\MatrixContracts.cs') -Raw
foreach ($marker in @(
    'MatrixApplicationRecipe',
    'MatrixPlan',
    'MatrixSufficiencyProfile',
    'MatrixAttemptRecord',
    'MatrixAttemptLedger',
    'MatrixApplicationSummary',
    'MatrixRunSummary',
    'MatrixComparison',
    'MatrixEvidenceSufficiency',
    'MatrixDecisionKind')) {
    if (-not $contracts.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Matrix contract is missing: $marker"
    }
}

$windowsAuthority = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Matrix.Windows\FixedMatrixTargetActivator.cs') -Raw
if (-not $windowsAuthority.Contains(
        'MatrixApplicationTarget target',
        [StringComparison]::Ordinal)) {
    throw 'Windows activation authority does not accept only the fixed target enum.'
}
if ($windowsAuthority -match
    '(?s)public async Task<MatrixActivationOutcome> ActivateAsync\(\s*MatrixApplicationRecipe') {
    throw 'Windows activation authority exposes a caller-supplied recipe.'
}

$cli = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Cli\MatrixCli.cs') -Raw
foreach ($command in @(
    'matrix-validate',
    'matrix-run',
    'matrix-resume',
    'matrix-aggregate',
    'matrix-compare')) {
    if (-not $cli.Contains($command, [StringComparison]::Ordinal)) {
        throw "Matrix CLI command is missing: $command"
    }
}
foreach ($forbidden in @(
    'ExecutablePath',
    'CommandLine',
    'Arguments',
    'WorkingDirectory',
    'WindowTitle',
    'ProcessId',
    'UserName',
    'MachineName')) {
    if ($contracts.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Matrix contracts expose a forbidden local/arbitrary field: $forbidden"
    }
}

$catalog = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Matrix\FixedMatrixRecipeCatalog.cs') -Raw
foreach ($alias in @(
    'sample-target',
    'notepad',
    'file-explorer',
    'windows-settings',
    'edge',
    'vscode',
    'github-desktop',
    'calculator')) {
    if (-not $catalog.Contains($alias, [StringComparison]::Ordinal)) {
        throw "Fixed matrix catalog is missing alias: $alias"
    }
}

$matrixSource = Get-ChildItem -LiteralPath (
        Join-Path $root 'src\AgentAccess.Evaluation.Matrix') -Filter '*.cs' -File |
    ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw } |
    Out-String
foreach ($forbidden in @(
    'System.Windows.Automation',
    'AgentAccess.Windows',
    'AgentAccess.Provider',
    'AgentAccess.Authorization',
    'AgentAccess.Credentials',
    'HttpListener',
    'WebApplication',
    'Process.Start')) {
    if ($matrixSource.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Platform-neutral matrix engine crosses a forbidden authority boundary: $forbidden"
    }
}

$project = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Evaluation.Matrix\AgentAccess.Evaluation.Matrix.csproj') -Raw
foreach ($requiredReference in @(
    'AgentAccess.Evaluation.Contracts',
    'AgentAccess.Evaluation')) {
    if (-not $project.Contains($requiredReference, [StringComparison]::Ordinal)) {
        throw "Matrix engine is missing required reference: $requiredReference"
    }
}
Write-Host 'PASS fixed recipe, bounded contract, authority, and sufficiency source boundary'
