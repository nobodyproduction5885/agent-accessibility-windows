[CmdletBinding()]
param([string] $Output = 'SOURCE_MANIFEST.sha256')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$outputPath = Join-Path $root $Output
$excludedDirectories = @(
    '.git', 'bin', 'obj', 'artifacts', 'publish', 'TestResults', 'coverage',
    '.vs', '.vscode', '.idea', '.nuget', '.dotnet', '.store', '.agentaccess',
    '.external-client', 'logs', 'evidence')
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

$files = Get-ChildItem $root -Recurse -File -Force | Where-Object {
    $_.FullName -ne $outputPath -and
    -not (Test-IsLocalStateFile $_) -and
    -not (([IO.Path]::GetRelativePath($root, $_.FullName) -split '[\\/]') |
        Where-Object { $_ -in $excludedDirectories })
} | Sort-Object FullName
$lines = foreach ($file in $files) {
    $hash = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
    "$hash  $relative"
}
[IO.File]::WriteAllLines($outputPath, $lines, [Text.UTF8Encoding]::new($false))
Write-Host "Wrote $($files.Count) entries to $outputPath"
