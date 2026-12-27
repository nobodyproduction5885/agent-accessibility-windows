[CmdletBinding()]
param([string] $Output = 'agent-accessibility-windows-source.zip')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$destination = if ([IO.Path]::IsPathRooted($Output)) { $Output } else {
    Join-Path (Split-Path -Parent $root) $Output
}
$staging = Join-Path ([IO.Path]::GetTempPath()) ("agentaccess-source-" + [Guid]::NewGuid())
$excludedDirectories = @(
    '.git', 'bin', 'obj', 'artifacts', 'publish', 'TestResults', 'coverage',
    '.vs', '.vscode', '.idea', '.nuget', '.dotnet', '.store', '.agentaccess',
    '.external-client', 'logs', 'evidence')
$excludedFiles = @('SOURCE_MANIFEST.sha256')
$excludedExtensions = @(
    '.zip', '.pfx', '.p12', '.key', '.pem', '.cer', '.crt',
    '.user', '.suo', '.userosscache', '.sln.docstates', '.cache', '.trx',
    '.coverage', '.coveragexml', '.binlog', '.nupkg', '.snupkg',
    '.tmp', '.temp', '.bak', '.orig', '.jsonl')

function Test-IsLocalStateFile([IO.FileInfo] $File) {
    $name = $File.Name
    if ($name -like 'agentaccess-diagnostic-*.json' -or
        $name -like 'provider-fault-*.json' -or
        $name -like 'provider-health-*.json' -or
        $name -like 'external-gateway-*.json' -or
        $name -like 'external-protocol-*.json' -or
        $name -like 'external-client-*.json' -or
        $name -like 'mcp-*.json' -or
        $name -like 'mcp-*.log' -or
        $name -like '*.agentaccess-binding.json' -or
        $name -like '*.agentaccess-export.json') { return $true }
    if ($File.Extension -eq '.json') {
        try {
            $content = Get-Content $File.FullName -Raw
            if (($content -match '"secretHash"\s*:' -and
                 $content -match '"clients"\s*:' -and
                 $content -match '"grants"\s*:') -or
                ($content -match '"targetIdentityHash"\s*:' -and
                 $content -match '"excludedFields"\s*:' -and
                 $content -match '"snapshotId"\s*:') -or
                ($content -match '"userSid"\s*:' -and
                 $content -match '"bindingId"\s*:')) { return $true }
        } catch { return $true }
    }
    return $name -eq '.env' -or
        ($name -like '.env.*' -and $name -ne '.env.example') -or
        $name -like '*.local.json' -or
        $name -eq 'authorization.json' -or
        $name -eq 'authorization.local.json' -or
        $name -like '*.jsonl*' -or
        $name -like '*.json.lock' -or
        $name -like '*.auth.lock' -or
        $name -like '*.sln.docstates' -or
        $name -in @('Thumbs.db', 'Desktop.ini', '.DS_Store') -or
        $name -like '~$*' -or
        $File.Extension -in $excludedExtensions
}

try {
    New-Item -ItemType Directory -Path $staging | Out-Null
    $files = Get-ChildItem $root -Recurse -File -Force | Where-Object {
        $relative = [IO.Path]::GetRelativePath($root, $_.FullName)
        $segments = $relative -split '[\\/]'
        -not ($segments | Where-Object { $_ -in $excludedDirectories }) -and
        $_.Name -notin $excludedFiles -and
        -not (Test-IsLocalStateFile $_)
    }
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($root, $file.FullName)
        $target = Join-Path $staging $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item $file.FullName $target
    }
    $destinationParent = Split-Path -Parent $destination
    if (-not (Test-Path $destinationParent)) {
        New-Item -ItemType Directory -Path $destinationParent -Force | Out-Null
    }
    if (Test-Path $destination) { Remove-Item $destination -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory(
        $staging, $destination,
        [IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Host "Wrote $($files.Count) source files to $destination"
} finally {
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
}
