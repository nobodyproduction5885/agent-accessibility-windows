[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$pairs = @(
    @('action-worker-request.json', 'action-worker.schema.json'),
    @('action-focus.json', 'ui-action-request.schema.json'),
    @('action-invoke-confirmed.json', 'ui-action-request.schema.json'),
    @('action-set-range-confirmed.json', 'ui-action-request.schema.json'),
    @('action-set-value-confirmed.json', 'ui-action-request.schema.json'),
    @('action-toggle-on-confirmed.json', 'ui-action-request.schema.json'),
    @('active-version.json', 'active-version.schema.json'),
    @('authorization-client-create.json', 'authorization-client-request.schema.json'),
    @('authorization-grant-action-approval.json', 'authorization-grant-request.schema.json'),
    @('authorization-grant-element-search.json', 'authorization-grant-request.schema.json'),
    @('authorization-grant-read-sample.json', 'authorization-grant-request.schema.json'),
    @('external-hello.json', 'external-envelope.schema.json'),
    @('external-ready.json', 'external-ready.schema.json'),
    @('external-request-windows.json', 'external-envelope.schema.json'),
    @('installed-mcp-config.json', 'installed-mcp-config.schema.json'),
    @('manifest-signature.json', 'manifest-signature.schema.json'),
    @('provider-capture-request.json', 'provider-capture-request.schema.json'),
    @('release-manifest.json', 'release-manifest.schema.json'),
    @('secure-action-toggle.json', 'secure-ui-action-request.schema.json'),
    @('signer-policy-development.json', 'signer-policy.schema.json'),
    @('windows-identity-binding.json', 'windows-identity-binding.schema.json')
)

foreach ($pair in $pairs) {
    $example = Join-Path $root "examples\$($pair[0])"
    $schema = Join-Path $root "schemas\$($pair[1])"
    if (-not (Test-Path -LiteralPath $example -PathType Leaf) -or
        -not (Test-Path -LiteralPath $schema -PathType Leaf)) {
        throw "Schema/example pair is missing: $($pair -join ' -> ')"
    }
    $json = Get-Content -LiteralPath $example -Raw
    $null = $json | ConvertFrom-Json -AsHashtable -NoEnumerate
    $valid = if ($pair[1] -eq 'secure-ui-action-request.schema.json') {
        $schemaDocument = Get-Content -LiteralPath $schema -Raw |
            ConvertFrom-Json -AsHashtable -NoEnumerate
        $schemaDocument.properties.action = Get-Content -LiteralPath (
            Join-Path $root 'schemas\ui-action-request.schema.json') -Raw |
            ConvertFrom-Json -AsHashtable -NoEnumerate
        $resolvedSchema = $schemaDocument | ConvertTo-Json -Depth 100 -Compress
        $json | Test-Json -Schema $resolvedSchema -ErrorAction Stop
    }
    else {
        $json | Test-Json -SchemaFile $schema -ErrorAction Stop
    }
    if (-not $valid) {
        throw "Example failed its schema: $($pair[0])"
    }
}

Write-Host "PASS schema/example contracts: $($pairs.Count) pairs"
