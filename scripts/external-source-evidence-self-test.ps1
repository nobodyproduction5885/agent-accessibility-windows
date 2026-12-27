[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$name = 'external-source-evidence-' + [Guid]::NewGuid().ToString('N')
$testRoot = Join-Path $root $name
$manifestName = "$name.sha256"
$manifestPath = Join-Path $root $manifestName
$packagePath = Join-Path ([IO.Path]::GetTempPath()) "$name.zip"

function Write-TestFile([string] $Relative, [string] $Content) {
    $path = Join-Path $testRoot $Relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
    [IO.File]::WriteAllText($path, $Content, [Text.UTF8Encoding]::new($false))
}

try {
    New-Item -ItemType Directory -Path $testRoot | Out-Null
    Write-TestFile 'external-gateway-synthetic.json' '{"clientId":"synthetic"}'
    Write-TestFile 'external-protocol-synthetic.json' '{"requestId":"synthetic"}'
    Write-TestFile 'external-client-synthetic.json' '{"bindingId":"synthetic"}'
    Write-TestFile 'mcp-synthetic.json' '{"tool":"synthetic"}'
    Write-TestFile 'mcp-synthetic.log' 'synthetic protocol log'
    Write-TestFile 'synthetic.agentaccess-binding.json' '{"userSid":"synthetic"}'
    Write-TestFile '.external-client/session.json' '{"secret":"synthetic"}'
    Write-TestFile 'included-external-contract.json' '{"schemaVersion":"1.0"}'

    $ignored = @(
        "$name/external-gateway-synthetic.json",
        "$name/external-protocol-synthetic.json",
        "$name/external-client-synthetic.json",
        "$name/mcp-synthetic.json",
        "$name/mcp-synthetic.log",
        "$name/synthetic.agentaccess-binding.json",
        "$name/.external-client/session.json")
    foreach ($entry in $ignored) {
        & git -C $root check-ignore --quiet -- $entry
        if ($LASTEXITCODE -ne 0) { throw "External local artifact is not Git-ignored: $entry" }
    }

    & (Join-Path $PSScriptRoot 'generate-manifest.ps1') -Output $manifestName
    $manifestEntries = @(Get-Content $manifestPath | ForEach-Object { ($_ -split '  ', 2)[1] })
    & (Join-Path $PSScriptRoot 'package-source.ps1') -Output $packagePath
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($packagePath)
    try {
        $packageEntries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    } finally { $archive.Dispose() }

    foreach ($entry in $ignored) {
        if ($entry -in $manifestEntries -or $entry -in $packageEntries) {
            throw "External local artifact entered source evidence: $entry"
        }
    }
    foreach ($entry in @(
        'schemas/external-envelope.schema.json',
        'examples/external-hello.json',
        'src/AgentAccess.External.Protocol/AgentAccess.External.Protocol.csproj',
        'src/AgentAccess.Mcp/AgentAccess.Mcp.csproj',
        "$name/included-external-contract.json")) {
        if ($entry -notin $manifestEntries -or $entry -notin $packageEntries) {
            throw "Expected external source artifact is missing: $entry"
        }
    }

    Write-Host 'PASS external gateway, identity, MCP, and transcript source-evidence exclusions'
} finally {
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $manifestPath -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $packagePath -Force -ErrorAction SilentlyContinue
}
