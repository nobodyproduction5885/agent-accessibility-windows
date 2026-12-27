[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$pairs = @(
    @('semantic-score-profile.json', 'evaluation-weight-profile.schema.json'),
    @('evaluation-plan.json', 'evaluation-plan.schema.json'),
    @('evaluation-run-evidence.json', 'evaluation-run-evidence.schema.json'),
    @('evaluation-run-report.json', 'evaluation-run-report.schema.json'),
    @('evaluation-comparison.json', 'evaluation-comparison.schema.json'))

foreach ($pair in $pairs) {
    $example = Join-Path $root "examples\$($pair[0])"
    $schema = Join-Path $root "schemas\$($pair[1])"
    if (-not (Test-Path -LiteralPath $example -PathType Leaf) -or
        -not (Test-Path -LiteralPath $schema -PathType Leaf)) {
        throw "Evaluation schema/example pair is missing: $($pair -join ' -> ')"
    }
    $json = Get-Content -LiteralPath $example -Raw
    $null = $json | ConvertFrom-Json -AsHashtable -NoEnumerate
    $valid = $json | Test-Json -SchemaFile $schema -ErrorAction Stop
    if (-not $valid) {
        throw "Evaluation example failed its schema: $($pair[0])"
    }
    $schemaText = Get-Content -LiteralPath $schema -Raw
    foreach ($marker in @(
        '"additionalProperties": false',
        'https://json-schema.org/draft/2020-12/schema')) {
        if (-not $schemaText.Contains($marker, [StringComparison]::Ordinal)) {
            throw "Evaluation schema is missing strict marker '$marker': $($pair[1])"
        }
    }
}

Write-Host "PASS strict evaluation schema/example contracts: $($pairs.Count) pairs"
