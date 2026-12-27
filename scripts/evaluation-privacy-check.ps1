[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$contractsPath = Join-Path $root `
    'src\AgentAccess.Evaluation.Contracts\EvaluationContracts.cs'
$formatterPath = Join-Path $root `
    'src\AgentAccess.Evaluation\EvaluationReportFormatter.cs'
$contracts = Get-Content -LiteralPath $contractsPath -Raw
$formatter = Get-Content -LiteralPath $formatterPath -Raw

foreach ($forbidden in @(
    'WindowTitle',
    'ElementName',
    'ElementValue',
    'RuntimeId',
    'ProcessId',
    'NativeWindowHandle',
    'ExecutablePath',
    'CommandLine',
    'ScreenshotBase64',
    'OcrText',
    'MachineName',
    'UserName')) {
    if ($contracts.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Default evaluation contracts expose forbidden evidence: $forbidden"
    }
}

foreach ($required in @(
    'ApplicationAlias',
    'ApplicationFingerprint',
    'EvidenceCount',
    'EligibleCount',
    'EvaluationPrivacyPolicy')) {
    if (-not $contracts.Contains($required, [StringComparison]::Ordinal)) {
        throw "Evaluation privacy contract is missing marker: $required"
    }
}

foreach ($forbidden in @(
    '.Name',
    '.Value',
    'Window.Title',
    'ProcessName',
    'Environment.UserName',
    'Environment.MachineName')) {
    if ($formatter.Contains($forbidden, [StringComparison]::Ordinal)) {
        throw "Default evaluation report reads raw UI or local identity: $forbidden"
    }
}

$examples = @(Get-ChildItem -LiteralPath (Join-Path $root 'examples') `
    -Filter 'evaluation-*.json' -File) + @(
    Get-Item -LiteralPath (Join-Path $root 'examples\semantic-score-profile.json'))
foreach ($file in $examples) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    foreach ($pattern in @(
        '[A-Za-z]:\\',
        '/Users/',
        '/home/',
        'DESKTOP-',
        'plaintextSecret',
        'secretValue',
        'rawPassword',
        'windowTitle',
        'elementName',
        'elementValue')) {
        if ($text -match $pattern) {
            throw "Evaluation example contains private/raw evidence '$pattern': $($file.Name)"
        }
    }
}

$gitignore = Get-Content -LiteralPath (Join-Path $root '.gitignore') -Raw
foreach ($pattern in @(
    'evaluation-evidence-*.json',
    'evaluation-report-*.json',
    'evaluation-comparison-*.json',
    'agent-accessibility-score-*.md')) {
    if (-not $gitignore.Contains($pattern, [StringComparison]::Ordinal)) {
        throw "Evaluation output is not ignored: $pattern"
    }
}

Write-Host 'PASS evaluation default evidence excludes raw UI text, local identity, paths, secrets, pixels, and generated reports'
