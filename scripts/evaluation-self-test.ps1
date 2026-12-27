[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root `
    'src\AgentAccess.Evaluation.SelfTest\AgentAccess.Evaluation.SelfTest.csproj'
$output = & dotnet run --project $project -c Release --no-build 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "Evaluation self-tests failed: $($output -join [Environment]::NewLine)"
}
$text = $output -join "`n"
$required = @(
    'strict JSON rejects unknown members',
    'strict JSON rejects duplicate members',
    'strict JSON rejects numeric enums',
    'plan rejects path-bearing aliases',
    'default weights are complete and total one hundred',
    'weight profile rejects duplicate dimensions',
    'read-only scenario rejects attempted actions',
    'noninteractive elements are not penalized for actions',
    'missing evidence is not converted to zero score',
    'perfect semantic evidence scores one hundred',
    'password value exposure blocks independently of score',
    'truncation lowers confidence',
    'missing names produce application findings',
    'custom surfaces recommend semantic adapters',
    'legacy signals recommend legacy adapter',
    'AgentAccess failures recommend product correction',
    'insufficient coverage recommends more evidence',
    'fallback perception is never inferred from custom surface',
    'comparison detects regression',
    'comparison detects improvement',
    'comparison rejects incompatible profiles',
    'comparison rejects incompatible application fingerprints',
    'snapshot extraction detects duplicate identity and password exposure',
    'observation extraction preserves bounded metrics',
    'finding identities are deterministic',
    'transport mismatch is classified as AgentAccess defect',
    'run groups scenarios by application alias',
    'Markdown report contains no raw UI text',
    'run rejects weight profile mismatch',
    'run rejects conflicting fingerprints for one alias',
    'mixed null and nonnull fingerprints preserve the known identity',
    'blocked collection cannot smuggle semantic evidence',
    'blocked collection remains blocked and unscored',
    'duplicate identities produce a distinct finding',
    'relationship extraction counts only eligible elements',
    'coalesced and unexpected observations remain explicit',
    'unknown and denied actions retain AgentAccess origin',
    'transport privacy failure is independently critical',
    'deep report validation rejects duplicate dimensions',
    'deep report validation rejects duplicate findings',
    'report serialization round trip remains deeply valid',
    'maximum bounded evidence is accepted and overflow is rejected',
    'midpoint rounding is away from zero',
    'low coverage with high measured score is withheld',
    'high coverage critical evidence keeps score but blocks',
    'provider instability lowers confidence',
    'comparison movement below threshold is unchanged',
    'new critical finding overrides score movement',
    'comparison preserves new and resolved finding identities',
    'one fingerprint conflict makes the run pair not comparable',
    'application aggregation preserves unevaluated dimensions',
    'report ordering is deterministic',
    'fallback recommendation requires explicit reviewed evidence',
    'legacy signals take precedence over unsupported classification',
    'zero eligible units remain not evaluated',
    'comparison rejects application set drift',
    'comparison rejects unproven fingerprints',
    'profile validation rejects tampered application aggregate',
    'profile validation rejects tampered report aggregate',
    'profile validation rejects recommendation finding drift')
foreach ($name in $required) {
    if (-not $text.Contains("PASS $name", [StringComparison]::Ordinal)) {
        throw "Required evaluation test did not execute: $name"
    }
}
if ($text -notmatch "Evaluation self-tests:\s+$($required.Count)/$($required.Count) passed") {
    throw 'Evaluation self-test summary did not report a complete pass.'
}

$cli = Join-Path $root `
    'src\AgentAccess.Evaluation.Cli\bin\Release\net10.0-windows\AgentAccess.Evaluation.Cli.exe'
if (-not (Test-Path -LiteralPath $cli -PathType Leaf)) {
    throw 'The Release evaluation CLI is unavailable.'
}
$temporaryRoot = Join-Path ([IO.Path]::GetTempPath()) `
    ('agentaccess-evaluation-cli-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $temporaryRoot)
try {
    $evidence = Join-Path $root 'examples\evaluation-run-evidence.json'
    $profile = Join-Path $root 'examples\semantic-score-profile.json'
    $exampleReport = Join-Path $root 'examples\evaluation-run-report.json'
    $report = Join-Path $temporaryRoot 'evaluation-report.json'
    $reportMarkdown = Join-Path $temporaryRoot 'evaluation-report.md'
    $comparison = Join-Path $temporaryRoot 'evaluation-comparison.json'
    $comparisonMarkdown = Join-Path $temporaryRoot 'evaluation-comparison.md'

    $scoreOutput = & $cli score $evidence $profile $report $reportMarkdown 2>&1
    if ($LASTEXITCODE -ne 0 -or
        ($scoreOutput -join "`n") -ne 'EVALUATION_SCORE_OK') {
        throw 'The offline evaluation score CLI failed.'
    }
    $compareOutput = & $cli compare `
        $exampleReport $exampleReport $profile $comparison $comparisonMarkdown 2>&1
    if ($LASTEXITCODE -ne 0 -or
        ($compareOutput -join "`n") -ne 'EVALUATION_COMPARE_OK') {
        throw 'The offline evaluation compare CLI failed.'
    }
    foreach ($path in @($report, $reportMarkdown, $comparison, $comparisonMarkdown)) {
        $info = Get-Item -LiteralPath $path
        if ($info.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            $info.Length -le 0 -or $info.Length -gt 16MB) {
            throw "The evaluation CLI output is outside bounds: $($info.Name)"
        }
        $content = Get-Content -LiteralPath $path -Raw
        foreach ($forbidden in @(
            'synthetic-secret',
            'AgentAccess Sample Target',
            'NativeWindowHandle',
            'ProcessId',
            'WindowTitle')) {
            if ($content.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
                throw "The evaluation CLI output contains forbidden evidence: $forbidden"
            }
        }
    }
    $comparisonDocument = Get-Content -LiteralPath $comparison -Raw |
        ConvertFrom-Json -AsHashtable -NoEnumerate
    if ($comparisonDocument.classification -ne 'unchanged') {
        throw 'The identical offline comparison was not classified as unchanged.'
    }
    Write-Host 'PASS offline score and compare CLI strict examples, atomic outputs, bounds, and privacy scan'
}
finally {
    if (Test-Path -LiteralPath $temporaryRoot) {
        Remove-Item -LiteralPath $temporaryRoot -Recurse -Force
    }
}
Write-Host "PASS evaluation contracts, scoring, privacy, comparison, and recommendation tests: $($required.Count) required cases"
