[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Read-Required([string] $RelativePath) {
    $path = Join-Path $root $RelativePath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required evaluation source is missing: $RelativePath"
    }
    Get-Content -LiteralPath $path -Raw
}

$contracts = Read-Required `
    'src\AgentAccess.Evaluation.Contracts\EvaluationContracts.cs'
foreach ($marker in @(
    'AgentAccessEvaluationVersion',
    'AccessibilityDimension',
    'EvaluationWeightProfile',
    'ScenarioEvaluationEvidence',
    'DimensionScorecard',
    'EvaluationFinding',
    'EvaluationRunReport',
    'EvaluationComparison',
    'AdapterRecommendation')) {
    if (-not $contracts.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Evaluation contract is missing marker: $marker"
    }
}

$json = Read-Required `
    'src\AgentAccess.Evaluation.Contracts\EvaluationJson.cs'
foreach ($marker in @(
    'AllowDuplicateProperties = false',
    'UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow',
    'allowIntegerValues: false')) {
    if (-not $json.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Evaluation JSON is missing strict marker: $marker"
    }
}

$scorer = Read-Required 'src\AgentAccess.Evaluation\AccessibilityScorer.cs'
foreach ($marker in @(
    'MinimumAggregateCoverage',
    'EvaluationStatus.NotEvaluated',
    'HasCriticalFinding',
    'Coverage',
    'Confidence')) {
    if (-not $scorer.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Evaluation scoring source is missing marker: $marker"
    }
}

$recommendations = Read-Required `
    'src\AgentAccess.Evaluation\AdapterRecommendationEngine.cs'
if (-not $recommendations.Contains(
        'FallbackPerceptionCandidate',
        [StringComparison]::Ordinal) -or
    -not $recommendations.Contains(
        'requiresOwnerDecision = true',
        [StringComparison]::Ordinal)) {
    throw 'Fallback-perception recommendation is not explicitly owner-gated.'
}

$engineProject = Read-Required `
    'src\AgentAccess.Evaluation\AgentAccess.Evaluation.csproj'
foreach ($reference in @(
    'AgentAccess.Core',
    'AgentAccess.Evaluation.Contracts')) {
    if (-not $engineProject.Contains($reference, [StringComparison]::Ordinal)) {
        throw "Evaluation engine is missing required reference: $reference"
    }
}
foreach ($forbidden in @(
    'AgentAccess.Windows',
    'AgentAccess.Provider',
    'AgentAccess.Authorization',
    'AgentAccess.External.Server')) {
    if ($engineProject.Contains($forbidden, [StringComparison]::Ordinal)) {
        throw "Evaluation engine bypasses the intended semantic evidence boundary: $forbidden"
    }
}

$sourceFiles = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') `
    -Filter '*.cs' -File -Recurse |
    Where-Object {
        $_.FullName -match 'AgentAccess\.Evaluation' -and
        $_.FullName -notmatch 'AgentAccess\.Evaluation\.Matrix\.Windows'
    })
$source = ($sourceFiles | ForEach-Object {
    Get-Content -LiteralPath $_.FullName -Raw
}) -join "`n"
foreach ($forbidden in @(
    'System.Windows.Automation',
    'SendInput(',
    'mouse_event(',
    'keybd_event(',
    'BitBlt(',
    'Graphics.CopyFromScreen',
    'Windows.Media.Ocr',
    'Process.Start(',
    'new HttpClient',
    'NamedPipeClientStream',
    'NamedPipeServerStream',
    'TcpClient')) {
    if ($source.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Evaluation source introduces an unauthorized direct capability: $forbidden"
    }
}

Write-Host 'PASS evaluation contracts remain bounded, semantic-only, auditable, and owner-gated'
