[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$pairs = @(
    @('observation-event-page.json', 'ui-observation-event-page.schema.json'),
    @('observation-event.json', 'ui-observation-event.schema.json'),
    @('observation-provider-generation-lost.json', 'ui-observation-event.schema.json'),
    @('observation-start.json', 'ui-observation-start.schema.json')
)

foreach ($pair in $pairs) {
    $example = Join-Path $root "examples\$($pair[0])"
    $schema = Join-Path $root "schemas\$($pair[1])"
    if (-not (Test-Path -LiteralPath $example -PathType Leaf) -or
        -not (Test-Path -LiteralPath $schema -PathType Leaf)) {
        throw "Observation schema/example pair is missing: $($pair -join ' -> ')"
    }
    $json = Get-Content -LiteralPath $example -Raw
    $null = $json | ConvertFrom-Json -AsHashtable -NoEnumerate
    $valid = if ($pair[1] -eq 'ui-observation-event-page.schema.json') {
        $schemaDocument = Get-Content -LiteralPath $schema -Raw |
            ConvertFrom-Json -AsHashtable -NoEnumerate
        $schemaDocument.properties.events.items = Get-Content -LiteralPath (
            Join-Path $root 'schemas\ui-observation-event.schema.json') -Raw |
            ConvertFrom-Json -AsHashtable -NoEnumerate
        $resolvedSchema = $schemaDocument | ConvertTo-Json -Depth 100 -Compress
        $json | Test-Json -Schema $resolvedSchema -ErrorAction Stop
    }
    else {
        $json | Test-Json -SchemaFile $schema -ErrorAction Stop
    }
    if (-not $valid) {
        throw "Observation example failed its schema: $($pair[0])"
    }
}

Write-Host "PASS observation schema/example contracts: $($pairs.Count) pairs"
