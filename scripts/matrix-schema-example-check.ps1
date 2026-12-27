[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$pairs = @(
    @('matrix-plan.json', 'matrix-plan.schema.json'),
    @('matrix-sufficiency-profile.json', 'matrix-sufficiency-profile.schema.json'),
    @('matrix-attempt.json', 'matrix-attempt.schema.json'),
    @('matrix-ledger.json', 'matrix-ledger.schema.json'),
    @('matrix-application-summary.json', 'matrix-application-summary.schema.json'),
    @('matrix-run-summary.json', 'matrix-run-summary.schema.json'),
    @('matrix-comparison.json', 'matrix-comparison.schema.json'))
foreach ($pair in $pairs) {
    $example = Join-Path $root "examples\$($pair[0])"
    $schema = Join-Path $root "schemas\$($pair[1])"
    if (-not (Test-Path -LiteralPath $example -PathType Leaf) -or
        -not (Test-Path -LiteralPath $schema -PathType Leaf)) {
        throw "Matrix schema/example pair is missing: $($pair -join ' -> ')"
    }
    $json = Get-Content -LiteralPath $example -Raw
    $null = $json | ConvertFrom-Json -AsHashtable -NoEnumerate
    if ($pair[0] -eq 'matrix-ledger.json') {
        $envelopeSchema = Get-Content -LiteralPath $schema -Raw | ConvertFrom-Json -AsHashtable
        $envelopeSchema.properties.entries.items.properties.attempt = @{ type = 'object' }
        $outerSchema = $envelopeSchema | ConvertTo-Json -Depth 100
        if (-not ($json | Test-Json -Schema $outerSchema -ErrorAction Stop)) {
            throw "Matrix ledger example failed its strict envelope schema: $($pair[0])"
        }
        $attemptSchema = Join-Path $root 'schemas\matrix-attempt.schema.json'
        $document = $json | ConvertFrom-Json -AsHashtable -NoEnumerate
        foreach ($entry in $document.entries) {
            $attemptJson = $entry.attempt | ConvertTo-Json -Depth 100
            if (-not ($attemptJson | Test-Json -SchemaFile $attemptSchema -ErrorAction Stop)) {
                throw "Matrix ledger attempt failed its strict schema: $($pair[0])"
            }
        }
    }
    elseif (-not ($json | Test-Json -SchemaFile $schema -ErrorAction Stop)) {
        throw "Matrix example failed its strict schema: $($pair[0])"
    }
}
Write-Host "PASS matrix schema/example contracts: $($pairs.Count) pairs"
