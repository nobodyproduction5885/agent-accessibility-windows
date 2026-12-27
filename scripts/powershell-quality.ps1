[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scripts = Get-ChildItem (Join-Path $root 'scripts') -Filter '*.ps1' -File |
    Sort-Object FullName

$parserErrors = @()
foreach ($script in $scripts) {
    $tokens = $null
    $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile(
        $script.FullName,
        [ref]$tokens,
        [ref]$errors)
    foreach ($error in $errors) {
        $parserErrors += "$($script.Name):$($error.Extent.StartLineNumber): $($error.Message)"
    }
}

if ($parserErrors.Count -gt 0) {
    $parserErrors | ForEach-Object { Write-Error $_ }
    throw 'PowerShell parser validation failed.'
}

Write-Host "PASS PowerShell parser validation ($($scripts.Count) scripts)"

$jsonFiles = @(
    Get-ChildItem (Join-Path $root 'schemas') -Filter '*.json' -File -Recurse
    Get-ChildItem (Join-Path $root 'examples') -Filter '*.json' -File -Recurse
) | Sort-Object FullName
$jsonErrors = @()
foreach ($jsonFile in $jsonFiles) {
    try {
        $document = [Text.Json.JsonDocument]::Parse(
            (Get-Content $jsonFile.FullName -Raw))
        $document.Dispose()
    } catch {
        $jsonErrors += "$($jsonFile.Name): $($_.Exception.Message)"
    }
}

if ($jsonErrors.Count -gt 0) {
    $jsonErrors | ForEach-Object { Write-Error $_ }
    throw 'JSON syntax validation failed.'
}

Write-Host "PASS JSON syntax validation ($($jsonFiles.Count) files)"

$observationSchemaExamples = @(
    @('examples/observation-start.json',
        'schemas/ui-observation-start.schema.json'),
    @('examples/observation-event.json',
        'schemas/ui-observation-event.schema.json'),
    @('examples/observation-provider-generation-lost.json',
        'schemas/ui-observation-event.schema.json'))
foreach ($pair in $observationSchemaExamples) {
    $examplePath = Join-Path $root $pair[0]
    $schemaPath = Join-Path $root $pair[1]
    $valid = Get-Content $examplePath -Raw |
        Test-Json -SchemaFile $schemaPath -ErrorAction Stop
    if (-not $valid) {
        throw "Observation example '$($pair[0])' failed schema validation."
    }
}

# Test-Json cannot resolve the event-page schema's relative event-schema ref.
# Validate the page envelope with that item ref removed, then require the ref,
# both schemas, and the checked-in example to agree on the same wire version.
$eventSchemaPath = Join-Path $root 'schemas/ui-observation-event.schema.json'
$pageSchemaPath = Join-Path $root 'schemas/ui-observation-event-page.schema.json'
$pageExamplePath = Join-Path $root 'examples/observation-event-page.json'
$eventSchema = Get-Content $eventSchemaPath -Raw | ConvertFrom-Json -AsHashtable
$pageSchema = Get-Content $pageSchemaPath -Raw | ConvertFrom-Json -AsHashtable
$pageExample = Get-Content $pageExamplePath -Raw | ConvertFrom-Json -AsHashtable
$eventReference = $pageSchema['properties']['events']['items']['$ref']
if ($eventReference -ne [IO.Path]::GetFileName($eventSchemaPath)) {
    throw 'Observation event-page schema must reference the checked-in event schema.'
}

$eventVersion = $eventSchema['properties']['schemaVersion']['const']
$pageVersion = $pageSchema['properties']['schemaVersion']['const']
if ($eventVersion -ne '1.1' -or
    $pageVersion -ne $eventVersion -or
    $pageExample['schemaVersion'] -ne $eventVersion) {
    throw 'Observation event and event-page schema versions are not coordinated.'
}

$pageSchema['properties']['events']['items'] = [ordered]@{}
$localPageSchema = $pageSchema | ConvertTo-Json -Depth 100 -Compress
$pageValid = Get-Content $pageExamplePath -Raw |
    Test-Json -Schema $localPageSchema -ErrorAction Stop
if (-not $pageValid) {
    throw 'Observation event-page example failed envelope schema validation.'
}

Write-Host 'PASS observation 1.1 schema/example validation (4 examples)'

if (Get-Command Invoke-ScriptAnalyzer -ErrorAction SilentlyContinue) {
    $findings = @(
        Invoke-ScriptAnalyzer `
            -Path (Join-Path $root 'scripts') `
            -Recurse `
            -Severity Error,Warning)
    if ($findings.Count -gt 0) {
        $findings | Format-Table -AutoSize | Out-String | Write-Error
        throw 'PSScriptAnalyzer reported warnings or errors.'
    }

    Write-Host 'PASS PSScriptAnalyzer'
} else {
    Write-Warning 'PSScriptAnalyzer is not installed; parser validation passed, analyzer validation was not run.'
}
