[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$testName = 'source-evidence-' + [Guid]::NewGuid().ToString('N')
$testRoot = Join-Path $root $testName
$resolvedRoot = [IO.Path]::GetFullPath($root).TrimEnd(
    [IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$resolvedTestRoot = [IO.Path]::GetFullPath($testRoot)
if (-not $resolvedTestRoot.StartsWith(
        $resolvedRoot,
        [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Source-evidence test root escaped the repository.'
}

$manifestName = "$testName.sha256"
$manifestPath = Join-Path $root $manifestName
$packagePath = Join-Path ([IO.Path]::GetTempPath()) "$testName.zip"

function Write-TestFile([string] $Path, [string] $Content) {
    [IO.File]::WriteAllText(
        $Path,
        $Content,
        [Text.UTF8Encoding]::new($false))
}

try {
    New-Item -ItemType Directory -Path $testRoot | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $testRoot 'evidence') |
        Out-Null
    Write-TestFile (Join-Path $testRoot 'custom-audit.jsonl') '{"sequence":1}'
    Write-TestFile (Join-Path $testRoot 'custom-audit.jsonl.1') '{"sequence":0}'
    Write-TestFile (Join-Path $testRoot 'custom-store.json.lock') ''
    Write-TestFile (Join-Path $testRoot 'custom-store.json') (
        '{"clients":[],"grants":[],"secretHash":"synthetic"}')
    Write-TestFile (Join-Path $testRoot 'agentaccess-diagnostic-synthetic.json') (
        '{"snapshotId":"x","targetIdentityHash":"y","excludedFields":[]}')
    Write-TestFile (Join-Path $testRoot 'provider-fault-synthetic.json') (
        '{"failureCode":"synthetic"}')
    Write-TestFile (Join-Path $testRoot 'provider-health-synthetic.json') (
        '{"state":"faulted"}')
    Write-TestFile (Join-Path $testRoot 'session.agentaccess-export.json') (
        '{"schemaVersion":"synthetic"}')
    Write-TestFile (Join-Path $testRoot 'evidence/agentaccess-screenshot-synthetic.png') (
        'synthetic screenshot evidence marker')
    Write-TestFile (Join-Path $testRoot 'evidence/agentaccess-window-image-synthetic.jpg') (
        'synthetic image evidence marker')
    Write-TestFile (Join-Path $testRoot 'synthetic-signing.pfx') (
        'synthetic signing marker')
    Write-TestFile (Join-Path $testRoot 'synthetic-signing.p12') (
        'synthetic signing marker')
    Write-TestFile (Join-Path $testRoot 'synthetic-signing.key') (
        'synthetic signing marker')
    Write-TestFile (Join-Path $testRoot 'synthetic-signing.pem') (
        'synthetic signing marker')
    Write-TestFile (Join-Path $testRoot 'synthetic-signing.cer') (
        'synthetic signing marker')
    Write-TestFile (Join-Path $testRoot 'synthetic-signing.crt') (
        'synthetic signing marker')
    Write-TestFile (Join-Path $testRoot '.env.synthetic') (
        'SYNTHETIC_TEST_MARKER=not-a-secret')
    Write-TestFile (Join-Path $testRoot 'credentials.local.json') (
        '{"synthetic":true}')
    Write-TestFile (Join-Path $testRoot 'included-contract.json') (
        '{"schemaVersion":"1.0"}')
    Write-TestFile (Join-Path $testRoot 'included-source-asset.png') (
        'synthetic checked-in source asset marker')

    $gitIgnored = @(
        "$testName/custom-audit.jsonl",
        "$testName/provider-health-synthetic.json",
        "$testName/session.agentaccess-export.json",
        "$testName/evidence/agentaccess-screenshot-synthetic.png",
        "$testName/evidence/agentaccess-window-image-synthetic.jpg",
        "$testName/synthetic-signing.pfx",
        "$testName/synthetic-signing.p12",
        "$testName/synthetic-signing.key",
        "$testName/synthetic-signing.pem",
        "$testName/synthetic-signing.cer",
        "$testName/synthetic-signing.crt",
        "$testName/.env.synthetic",
        "$testName/credentials.local.json")
    foreach ($entry in $gitIgnored) {
        & git -C $root check-ignore --quiet -- $entry
        if ($LASTEXITCODE -ne 0) {
            throw "Local evidence artifact '$entry' is not ignored by Git."
        }
    }

    $previousNativeErrorPreference = $PSNativeCommandUseErrorActionPreference
    $PSNativeCommandUseErrorActionPreference = $false
    try {
        & git -C $root check-ignore --quiet -- "$testName/included-source-asset.png"
        $sourceAssetIgnoreExitCode = $LASTEXITCODE
    }
    finally {
        $PSNativeCommandUseErrorActionPreference = $previousNativeErrorPreference
    }
    if ($sourceAssetIgnoreExitCode -notin @(0, 1)) {
        throw 'Git ignore probe for a normal checked-in PNG source asset failed.'
    }
    $sourceAssetIgnored = $sourceAssetIgnoreExitCode -eq 0
    $global:LASTEXITCODE = 0
    if ($sourceAssetIgnored) {
        throw 'A normal checked-in PNG source asset must not be ignored.'
    }

    & (Join-Path $PSScriptRoot 'generate-manifest.ps1') -Output $manifestName
    $manifestEntries = @(Get-Content $manifestPath | ForEach-Object {
        ($_ -split '  ', 2)[1]
    })

    & (Join-Path $PSScriptRoot 'package-source.ps1') -Output $packagePath
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($packagePath)
    try {
        $packageEntries = @($archive.Entries | ForEach-Object {
            $_.FullName.Replace('\', '/')
        })
    } finally {
        $archive.Dispose()
    }

    $excluded = @(
        "$testName/custom-audit.jsonl",
        "$testName/custom-audit.jsonl.1",
        "$testName/custom-store.json.lock",
        "$testName/custom-store.json",
        "$testName/agentaccess-diagnostic-synthetic.json",
        "$testName/provider-fault-synthetic.json",
        "$testName/provider-health-synthetic.json",
        "$testName/session.agentaccess-export.json",
        "$testName/evidence/agentaccess-screenshot-synthetic.png",
        "$testName/evidence/agentaccess-window-image-synthetic.jpg",
        "$testName/synthetic-signing.pfx",
        "$testName/synthetic-signing.p12",
        "$testName/synthetic-signing.key",
        "$testName/synthetic-signing.pem",
        "$testName/synthetic-signing.cer",
        "$testName/synthetic-signing.crt",
        "$testName/.env.synthetic",
        "$testName/credentials.local.json")
    foreach ($entry in $excluded) {
        if ($entry -in $manifestEntries -or $entry -in $packageEntries) {
            throw "Local authorization/provider artifact '$entry' entered source evidence."
        }
    }

    $included = @(
        '.env.example',
        'schemas/authorization-grant-request.schema.json',
        'examples/authorization-client-create.json',
        'src/AgentAccess.Provider.Protocol/AgentAccess.Provider.Protocol.csproj',
        'src/AgentAccess.DeveloperView/AgentAccess.DeveloperView.csproj',
        "$testName/included-contract.json",
        "$testName/included-source-asset.png")
    foreach ($entry in $included) {
        if ($entry -notin $manifestEntries -or $entry -notin $packageEntries) {
            throw "Expected source artifact '$entry' is missing from source evidence."
        }
    }

    Write-Host 'PASS source manifest and package local-state exclusions'
} finally {
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $manifestPath -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $packagePath -Force -ErrorAction SilentlyContinue
}
