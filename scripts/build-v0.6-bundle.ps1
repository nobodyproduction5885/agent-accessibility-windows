[CmdletBinding()]
param(
    [string] $OutputRoot,
    [ValidateSet('x64')]
    [string] $Architecture = 'x64',
    [Parameter(Mandatory)]
    [string] $SignerPolicyPath,
    [Parameter(Mandatory)]
    [string] $CertificateThumbprint,
    [string] $TimestampServer,
    [string] $SignToolPath,
    [string] $MinimumRollbackVersion = '0.5.0',
    [int] $CompatibilityVersion = 1,
    [int] $StateMigrationVersion = 1,
    [ValidatePattern('^dev(?:\.[1-9][0-9]*)?$')]
    [string] $PrivateVersionSuffix = 'dev',
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) {
    throw 'The canonical private signed bundle builder requires Windows.'
}
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$version = $props.SelectSingleNode('/Project/PropertyGroup/VersionPrefix').InnerText
$sourceSuffix = $props.SelectSingleNode('/Project/PropertyGroup/VersionSuffix').InnerText
if ($version -notin @('0.6.0', '0.7.0') -or $sourceSuffix -ne 'dev') {
    throw 'The bundle builder requires an authorized private v0.6 or v0.7 source version.'
}
$productVersion = "$version-$PrivateVersionSuffix"
if ($SkipBuild) {
    throw 'The promotion path cannot skip its exact release build.'
}

$sourceStatus = @(& git -C $root status --porcelain=v1 --untracked-files=all 2>&1)
if ($LASTEXITCODE -ne 0) {
    throw 'The source repository status could not be resolved.'
}
if ($sourceStatus.Count -ne 0) {
    throw 'Release promotion requires an exactly clean source tree.'
}
$sourceSha = (& git -C $root rev-parse --verify HEAD 2>&1).Trim()
if ($LASTEXITCODE -ne 0 -or $sourceSha -notmatch '^[A-Fa-f0-9]{40}$') {
    throw 'The exact source commit could not be resolved.'
}
$upstreamSha = (& git -C $root rev-parse --verify '@{upstream}' 2>&1).Trim()
if ($LASTEXITCODE -ne 0 -or $upstreamSha -notmatch '^[A-Fa-f0-9]{40}$') {
    throw 'The branch upstream could not be resolved.'
}
$divergenceText = (& git -C $root rev-list --left-right --count 'HEAD...@{upstream}' 2>&1).Trim()
if ($LASTEXITCODE -ne 0 -or $divergenceText -notmatch '^([0-9]+)\s+([0-9]+)$') {
    throw 'The source branch divergence could not be resolved.'
}
$branchAheadCount = [int]$Matches[1]
$branchBehindCount = [int]$Matches[2]
if ($branchAheadCount -ne 0 -or $branchBehindCount -ne 0 -or
    $sourceSha -ne $upstreamSha) {
    throw 'Release promotion requires exact 0 0 branch divergence.'
}

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $root "artifacts\$version"
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$repositoryRoot = [IO.Path]::GetFullPath($root)
$outputVolumeRoot = [IO.Path]::GetPathRoot($OutputRoot)
if ([string]::IsNullOrWhiteSpace($outputVolumeRoot) -or
    $OutputRoot.TrimEnd('\', '/') -eq $outputVolumeRoot.TrimEnd('\', '/') -or
    $OutputRoot -eq $repositoryRoot) {
    throw 'The bundle output root cannot be the repository root.'
}

$policyPath = [IO.Path]::GetFullPath($SignerPolicyPath)
if (-not (Test-Path -LiteralPath $policyPath -PathType Leaf)) {
    throw 'The signer policy is unavailable.'
}
$policyJson = Get-Content -LiteralPath $policyPath -Raw
$policy = $policyJson | ConvertFrom-Json -AsHashtable -NoEnumerate
if ($policy.schemaVersion -ne '1.0' -or
    $policy.profile -notin @('development', 'production') -or
    $policy.policyId -notmatch '^[A-Za-z0-9_.-]{1,128}$' -or
    $policy.minimumProductVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'The signer policy is outside the canonical private contract.'
}
$normalizedThumbprint = $CertificateThumbprint.Replace(' ', '').ToUpperInvariant()
if ($normalizedThumbprint -notmatch '^[A-F0-9]{40,128}$' -or
    $policy.allowedCertificateThumbprints -notcontains $normalizedThumbprint) {
    throw 'The selected certificate is not allowed by the signer policy.'
}
$certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$normalizedThumbprint"
if ($null -eq $certificate -or -not $certificate.HasPrivateKey) {
    throw 'The selected signing certificate is unavailable.'
}
if ($certificate.Subject -ne $policy.publisherSubject) {
    throw 'The selected certificate subject does not match the signer policy.'
}
$trustFiles = [ordered]@{}
$resolvedSignTool = $null
if ($policy.profile -eq 'production') {
    $timestampUri = $null
    if ([string]::IsNullOrWhiteSpace($TimestampServer) -or
        -not [Uri]::TryCreate(
            $TimestampServer,
            [UriKind]::Absolute,
            [ref]$timestampUri) -or
        $timestampUri.Scheme -ne 'https' -or
        -not [bool]$policy.requireTimestamp -or
        -not [bool]$policy.requireOnlineRevocation) {
        throw 'Production signing requires HTTPS RFC 3161 timestamping and online revocation policy.'
    }
    if ([string]::IsNullOrWhiteSpace($SignToolPath)) {
        $command = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
        if ($null -eq $command) {
            throw 'Production signing requires an explicit Windows SDK signtool.exe.'
        }
        $resolvedSignTool = $command.Source
    }
    else {
        $resolvedSignTool = [IO.Path]::GetFullPath($SignToolPath)
    }
    if (-not (Test-Path -LiteralPath $resolvedSignTool -PathType Leaf) -or
        [IO.Path]::GetFileName($resolvedSignTool) -ne 'signtool.exe') {
        throw 'The selected production signing tool is invalid.'
    }

    $trustRoot = Split-Path -Parent $policyPath
    foreach ($name in @(
        'release-policy-authority.json',
        'production-signer-policy-envelope.json',
        'release-trust-state.json')) {
        $path = Join-Path $trustRoot $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "The production trust input is missing: $name"
        }
        $item = Get-Item -LiteralPath $path -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "The production trust input is a reparse point: $name"
        }
        $null = Get-Content -LiteralPath $path -Raw |
            ConvertFrom-Json -AsHashtable -NoEnumerate
        $trustFiles[$name] = $path
    }
    $optionalRevocation = Join-Path $trustRoot 'signer-revocation.json'
    if (Test-Path -LiteralPath $optionalRevocation -PathType Leaf) {
        $item = Get-Item -LiteralPath $optionalRevocation -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The signer-revocation input is a reparse point.'
        }
        $null = Get-Content -LiteralPath $optionalRevocation -Raw |
            ConvertFrom-Json -AsHashtable -NoEnumerate
        $trustFiles['signer-revocation.json'] = $optionalRevocation
    }
}
elseif (-not [string]::IsNullOrWhiteSpace($TimestampServer) -or
    -not [string]::IsNullOrWhiteSpace($SignToolPath)) {
    throw 'Development signing does not accept production timestamp parameters.'
}
if ($MinimumRollbackVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$' -or
    $CompatibilityVersion -lt 1 -or
    $StateMigrationVersion -lt 1) {
    throw 'The rollback, compatibility, or state-migration identity is invalid.'
}

$bundleName = "agentaccess-$productVersion-$Architecture"
$bundleRoot = Join-Path $OutputRoot $bundleName
$payloadRoot = Join-Path $bundleRoot 'payload'
$archivePath = Join-Path $OutputRoot "$bundleName.zip"
if ((Split-Path -Leaf $bundleRoot) -notmatch '^agentaccess-[A-Za-z0-9.-]+-(?:x64)$' -or
    (Split-Path -Parent $bundleRoot) -ne $OutputRoot) {
    throw 'The computed bundle output is unsafe.'
}
if (Test-Path -LiteralPath $bundleRoot) {
    if ((Get-Item -LiteralPath $bundleRoot -Force).Attributes -band
        [IO.FileAttributes]::ReparsePoint) {
        throw 'The existing bundle output is a reparse point.'
    }
    Remove-Item -LiteralPath $bundleRoot -Recurse -Force
}
if (Test-Path -LiteralPath $archivePath) {
    if ((Get-Item -LiteralPath $archivePath -Force).Attributes -band
        [IO.FileAttributes]::ReparsePoint) {
        throw 'The existing archive output is a reparse point.'
    }
    Remove-Item -LiteralPath $archivePath -Force
}
New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null

$roles = @(
    [ordered]@{ Role='bootstrap'; Directory='bootstrap'; Project='src\AgentAccess.Bootstrap\AgentAccess.Bootstrap.csproj'; Executable='AgentAccess.Bootstrap.exe' },
    [ordered]@{ Role='setup'; Directory='setup'; Project='src\AgentAccess.Setup\AgentAccess.Setup.csproj'; Executable='AgentAccess.Setup.exe' },
    [ordered]@{ Role='secureHost'; Directory='secure-host'; Project='src\AgentAccess.SecureApi\AgentAccess.SecureApi.csproj'; Executable='AgentAccess.SecureApi.exe' },
    [ordered]@{ Role='providerWorker'; Directory='provider-worker'; Project='src\AgentAccess.Provider.Worker\AgentAccess.Provider.Worker.csproj'; Executable='AgentAccess.Provider.Worker.exe' },
    [ordered]@{ Role='mcpAdapter'; Directory='mcp'; Project='src\AgentAccess.Mcp\AgentAccess.Mcp.csproj'; Executable='AgentAccess.Mcp.exe' },
    [ordered]@{ Role='clientCli'; Directory='cli'; Project='src\AgentAccess.Cli\AgentAccess.Cli.csproj'; Executable='AgentAccess.Cli.exe' },
    [ordered]@{ Role='adminCli'; Directory='admin'; Project='src\AgentAccess.Admin\AgentAccess.Admin.csproj'; Executable='AgentAccess.Admin.exe' },
    [ordered]@{ Role='agentView'; Directory='agent-view'; Project='src\AgentAccess.Overlay\AgentAccess.Overlay.csproj'; Executable='AgentAccess.Overlay.exe' },
    [ordered]@{ Role='approvalDesk'; Directory='approval-desk'; Project='src\AgentAccess.ApprovalDesk\AgentAccess.ApprovalDesk.csproj'; Executable='AgentAccess.ApprovalDesk.exe' },
    [ordered]@{ Role='controlCenter'; Directory='control-center'; Project='src\AgentAccess.ControlCenter\AgentAccess.ControlCenter.csproj'; Executable='AgentAccess.ControlCenter.exe' }
)

$msbuildProperties = @(
    "-p:VersionSuffix=$PrivateVersionSuffix",
    "-p:AgentAccessSignerPolicyPath=$policyPath")
if ($policy.profile -eq 'production') {
    $msbuildProperties += @(
        "-p:AgentAccessReleasePolicyAuthorityPath=$($trustFiles['release-policy-authority.json'])",
        "-p:AgentAccessProductionSignerPolicyEnvelopePath=$($trustFiles['production-signer-policy-envelope.json'])",
        "-p:AgentAccessInitialReleaseTrustStatePath=$($trustFiles['release-trust-state.json'])")
    if ($trustFiles.Contains('signer-revocation.json')) {
        $msbuildProperties += "-p:AgentAccessSignerRevocationPath=$($trustFiles['signer-revocation.json'])"
    }
}

if (-not $SkipBuild) {
    $versionGate = if ($version -eq '0.7.0') {
        'version-v0.7-check.ps1'
    }
    else {
        'version-v0.6-check.ps1'
    }
    $solutionGate = if ($version -eq '0.7.0') {
        'solution-v0.7-check.ps1'
    }
    else {
        'solution-v0.6-check.ps1'
    }
    & (Join-Path $PSScriptRoot $versionGate)
    & (Join-Path $PSScriptRoot $solutionGate)
    $buildArguments = @(
        'build',
        (Join-Path $root 'AgentAccess.sln'),
        '-c',
        'Release',
        '--nologo') + $msbuildProperties
    $build = & dotnet @buildArguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Release build failed: $($build -join [Environment]::NewLine)"
    }
}

$entryRoleByPath = @{}
foreach ($role in $roles) {
    $destination = Join-Path $payloadRoot $role.Directory
    $project = Join-Path $root $role.Project
    $publishArguments = @(
        'publish',
        $project,
        '-c',
        'Release',
        '-r',
        "win-$Architecture",
        '--self-contained',
        'false',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '-o',
        $destination,
        '--nologo') + $msbuildProperties
    $publish = & dotnet @publishArguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Publish failed for $($role.Role): $($publish -join [Environment]::NewLine)"
    }
    $entry = Join-Path $destination $role.Executable
    if (-not (Test-Path -LiteralPath $entry -PathType Leaf)) {
        throw "Published entry point is missing for $($role.Role)."
    }
    $manifestEntry = "payload/$($role.Directory)/$($role.Executable)"
    $entryRoleByPath[$manifestEntry.ToLowerInvariant()] = $role.Role
}

$forbidden = @(Get-ChildItem -LiteralPath $payloadRoot -File -Recurse |
    Where-Object {
        $_.Name -match '(SelfTest|SampleTarget|FaultTarget)' -or
        $_.Extension -in @('.pfx', '.p12', '.pvk', '.key', '.snk', '.pdb')
    })
if ($forbidden.Count -ne 0) {
    throw 'The production payload contains a forbidden test, fault, symbol, or signing artifact.'
}

$signable = @(Get-ChildItem -LiteralPath $payloadRoot -File -Recurse |
    Where-Object { $_.Extension -in @('.exe', '.dll') })
$timestampThumbprints = [Collections.Generic.HashSet[string]]::new(
    [StringComparer]::Ordinal)
foreach ($file in $signable) {
    if ($policy.profile -eq 'production') {
        $signOutput = & $resolvedSignTool sign /sha1 $normalizedThumbprint `
            /fd SHA256 /tr $TimestampServer /td SHA256 $file.FullName 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "RFC 3161 Authenticode signing failed: $($signOutput -join [Environment]::NewLine)"
        }
        $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
    }
    else {
        $signature = Set-AuthenticodeSignature `
            -FilePath $file.FullName `
            -Certificate $certificate `
            -HashAlgorithm SHA256
    }
    $exactSigner = $null -ne $signature.SignerCertificate -and
        $signature.SignerCertificate.Thumbprint.Replace(' ', '').ToUpperInvariant() -eq
            $normalizedThumbprint
    $acceptedStatus = $signature.Status -eq 'Valid' -or
        ($policy.profile -eq 'development' -and
            $signature.Status -eq 'UnknownError' -and
            $exactSigner)
    if (-not $acceptedStatus -or -not $exactSigner) {
        throw 'Authenticode signing or exact-signer verification failed.'
    }
    if ($policy.profile -eq 'production') {
        if ($null -eq $signature.TimeStamperCertificate -or
            [string]::IsNullOrWhiteSpace(
                $signature.TimeStamperCertificate.Thumbprint)) {
            throw 'The production Authenticode signature lacks an RFC 3161 timestamp signer.'
        }
        [void]$timestampThumbprints.Add(
            $signature.TimeStamperCertificate.Thumbprint.Replace(
                ' ',
                '').ToUpperInvariant())
    }
}
if ($policy.profile -eq 'production' -and $timestampThumbprints.Count -ne 1) {
    throw 'The production payload contains mixed timestamp signer identities.'
}

Copy-Item -LiteralPath $policyPath -Destination (Join-Path $bundleRoot 'signer-policy.json')
foreach ($entry in $trustFiles.GetEnumerator()) {
    Copy-Item -LiteralPath $entry.Value -Destination (
        Join-Path $bundleRoot $entry.Key)
}

$packageOutput = & dotnet list (Join-Path $root 'AgentAccess.sln') package `
    --include-transitive --format json 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "NuGet package inventory failed: $($packageOutput -join [Environment]::NewLine)"
}
$packageInventory = ($packageOutput -join [Environment]::NewLine) |
    ConvertFrom-Json -AsHashtable -NoEnumerate
$packages = @()
foreach ($project in @($packageInventory.projects)) {
    foreach ($framework in @($project.frameworks)) {
        foreach ($package in @($framework.topLevelPackages)) {
            $packages += [ordered]@{
                name = [string]$package.id
                version = [string]$package.resolvedVersion
                direct = $true
            }
        }
        foreach ($package in @($framework.transitivePackages)) {
            $packages += [ordered]@{
                name = [string]$package.id
                version = [string]$package.resolvedVersion
                direct = $false
            }
        }
    }
}
$packages = @($packages |
    Sort-Object name, version, direct -Unique)
$createdAtUtc = [DateTimeOffset]::UtcNow
$packageId = "$bundleName-$($createdAtUtc.ToString('yyyyMMddHHmmss'))"
$sbomPath = Join-Path $bundleRoot 'sbom.spdx.json'
$sbom = [ordered]@{
    spdxVersion = 'SPDX-2.3'
    dataLicense = 'CC0-1.0'
    SPDXID = 'SPDXRef-DOCUMENT'
    name = $packageId
    documentNamespace = "https://nobodyworld.local/agentaccess/sbom/$packageId"
    creationInfo = [ordered]@{
        created = $createdAtUtc.ToString('O')
        creators = @('Tool: AgentAccess canonical private RC builder')
    }
    packages = @($packages | ForEach-Object {
        [ordered]@{
            SPDXID = 'SPDXRef-Package-' + ($_.name -replace '[^A-Za-z0-9.-]', '-')
            name = $_.name
            versionInfo = $_.version
            primaryPackagePurpose = 'LIBRARY'
            downloadLocation = 'NOASSERTION'
            filesAnalyzed = $false
            comment = if ($_.direct) { 'direct dependency' } else { 'transitive dependency' }
        }
    })
}
[IO.File]::WriteAllText(
    $sbomPath,
    ($sbom | ConvertTo-Json -Depth 20),
    [Text.UTF8Encoding]::new($false))

function Get-Sha256([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

[string[]]$relativeFiles = @(Get-ChildItem -LiteralPath $bundleRoot -File -Recurse |
    ForEach-Object {
        [IO.Path]::GetRelativePath($bundleRoot, $_.FullName).Replace('\', '/')
    })
[Array]::Sort($relativeFiles, [StringComparer]::OrdinalIgnoreCase)
$files = @()
foreach ($relative in $relativeFiles) {
    $file = Get-Item -LiteralPath (Join-Path $bundleRoot $relative)
    $key = $relative.ToLowerInvariant()
    $role = if ($entryRoleByPath.ContainsKey($key)) {
        $entryRoleByPath[$key]
    }
    elseif ($relative -eq 'sbom.spdx.json') {
        'sbom'
    }
    elseif ($relative -eq 'signer-policy.json') {
        'configurationTemplate'
    }
    elseif ($file.Extension -notin @('.exe', '.dll')) {
        'configurationTemplate'
    }
    else {
        'runtimeLibrary'
    }
    $files += [ordered]@{
        path = $relative
        role = $role
        size = [long]$file.Length
        sha256 = Get-Sha256 $file.FullName
        authenticodeRequired = $file.Extension -in @('.exe', '.dll')
    }
}
if (@($files | Where-Object {
        $_.role -eq 'runtimeLibrary' -and
        -not $_.authenticodeRequired
    }).Count -ne 0) {
    throw 'A non-executable support file was classified as a runtime library.'
}
$entryPoints = @($roles | ForEach-Object {
    [ordered]@{
        role = $_.Role
        path = "payload/$($_.Directory)/$($_.Executable)"
        arguments = @()
    }
})
$manifest = [ordered]@{
    schemaVersion = '1.0'
    productId = 'AgentAccess'
    productVersion = $productVersion
    packageId = $packageId
    architecture = $Architecture
    signerPolicyId = [string]$policy.policyId
    createdAtUtc = $createdAtUtc
    minimumRollbackVersion = $MinimumRollbackVersion
    compatibilityVersion = $CompatibilityVersion
    stateMigrationVersion = $StateMigrationVersion
    sbomPath = 'sbom.spdx.json'
    sbomSha256 = Get-Sha256 $sbomPath
    files = $files
    entryPoints = $entryPoints
}

function Get-CanonicalManifestBytes([Collections.IDictionary] $Manifest) {
    $stream = [IO.MemoryStream]::new()
    $options = [Text.Json.JsonWriterOptions]::new()
    $writer = [Text.Json.Utf8JsonWriter]::new($stream, $options)
    try {
        $writer.WriteStartObject()
        $writer.WriteString('schemaVersion', [string]$Manifest.schemaVersion)
        $writer.WriteString('productId', [string]$Manifest.productId)
        $writer.WriteString('productVersion', [string]$Manifest.productVersion)
        $writer.WriteString('packageId', [string]$Manifest.packageId)
        $writer.WriteString('architecture', [string]$Manifest.architecture)
        $writer.WriteString('signerPolicyId', [string]$Manifest.signerPolicyId)
        $writer.WriteString('createdAtUtc', [DateTimeOffset]$Manifest.createdAtUtc)
        $writer.WriteString('minimumRollbackVersion', [string]$Manifest.minimumRollbackVersion)
        $writer.WriteNumber('compatibilityVersion', [int]$Manifest.compatibilityVersion)
        $writer.WriteNumber('stateMigrationVersion', [int]$Manifest.stateMigrationVersion)
        $writer.WriteString('sbomPath', [string]$Manifest.sbomPath)
        $writer.WriteString('sbomSha256', [string]$Manifest.sbomSha256)
        $writer.WritePropertyName('files')
        $writer.WriteStartArray()
        foreach ($file in $Manifest.files) {
            $writer.WriteStartObject()
            $writer.WriteString('path', [string]$file.path)
            $writer.WriteString('role', [string]$file.role)
            $writer.WriteNumber('size', [long]$file.size)
            $writer.WriteString('sha256', [string]$file.sha256)
            $writer.WriteBoolean('authenticodeRequired', [bool]$file.authenticodeRequired)
            $writer.WriteEndObject()
        }
        $writer.WriteEndArray()
        $writer.WritePropertyName('entryPoints')
        $writer.WriteStartArray()
        foreach ($entry in $Manifest.entryPoints) {
            $writer.WriteStartObject()
            $writer.WriteString('role', [string]$entry.role)
            $writer.WriteString('path', [string]$entry.path)
            $writer.WritePropertyName('arguments')
            $writer.WriteStartArray()
            foreach ($argument in $entry.arguments) {
                $writer.WriteStringValue([string]$argument)
            }
            $writer.WriteEndArray()
            $writer.WriteEndObject()
        }
        $writer.WriteEndArray()
        $writer.WriteEndObject()
        $writer.Flush()
        return $stream.ToArray()
    }
    finally {
        $writer.Dispose()
        $stream.Dispose()
    }
}

$canonicalManifest = Get-CanonicalManifestBytes $manifest
$manifestPath = Join-Path $bundleRoot 'release.manifest.json'
[IO.File]::WriteAllBytes($manifestPath, $canonicalManifest)
$manifestHashBytes = [Security.Cryptography.SHA256]::HashData($canonicalManifest)
$manifestHash = [Convert]::ToHexString($manifestHashBytes).ToLowerInvariant()
$rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey(
    $certificate)
if ($null -eq $rsa) {
    throw 'The manifest signing certificate does not expose an RSA private key.'
}
try {
    $rawSignature = $rsa.SignData(
        $canonicalManifest,
        [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pkcs1)
}
finally {
    $rsa.Dispose()
}
$manifestTimestampToken = $null
if ($policy.profile -eq 'production') {
    Add-Type -AssemblyName System.Net.Http
    Add-Type -AssemblyName System.Security.Cryptography.Pkcs
    $request = [Security.Cryptography.Pkcs.Rfc3161TimestampRequest]::CreateFromData(
        $rawSignature,
        [Security.Cryptography.HashAlgorithmName]::SHA256,
        $null,
        $null,
        $true,
        $null)
    $requestBytes = $request.Encode()
    $client = [Net.Http.HttpClient]::new()
    $message = [Net.Http.HttpRequestMessage]::new(
        [Net.Http.HttpMethod]::Post,
        $TimestampServer)
    try {
        $client.Timeout = [TimeSpan]::FromSeconds(120)
        $message.Content = [Net.Http.ByteArrayContent]::new($requestBytes)
        $message.Content.Headers.ContentType =
            [Net.Http.Headers.MediaTypeHeaderValue]::new(
                'application/timestamp-query')
        $message.Headers.Accept.Add(
            [Net.Http.Headers.MediaTypeWithQualityHeaderValue]::new(
                'application/timestamp-reply'))
        $response = $client.SendAsync(
            $message,
            [Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        try {
            if (-not $response.IsSuccessStatusCode -or
                ($null -ne $response.Content.Headers.ContentLength -and
                    $response.Content.Headers.ContentLength -gt 4MB)) {
                throw 'The RFC 3161 timestamp service failed closed.'
            }
            $responseBytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            if ($responseBytes.Length -lt 1 -or $responseBytes.Length -gt 4MB) {
                throw 'The RFC 3161 timestamp response is outside bounds.'
            }
            $consumed = 0
            $token = $request.ProcessResponse($responseBytes, [ref]$consumed)
            if ($null -eq $token -or $consumed -ne $responseBytes.Length) {
                throw 'The RFC 3161 timestamp response is malformed.'
            }
            $manifestTimestampToken = [Convert]::ToBase64String(
                $token.AsSignedCms().Encode())
        }
        finally {
            $response.Dispose()
        }
    }
    finally {
        $message.Dispose()
        $client.Dispose()
    }
}
$signatureEnvelope = [ordered]@{
    schemaVersion = '1.0'
    policyId = [string]$policy.policyId
    manifestSha256 = $manifestHash
    algorithm = 'rsaSha256'
    signerCertificateBase64 = [Convert]::ToBase64String(
        $certificate.Export(
            [Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    signatureBase64 = [Convert]::ToBase64String($rawSignature)
    signedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
    timestampTokenBase64 = $manifestTimestampToken
}
$signaturePath = Join-Path $bundleRoot 'release.manifest.sig.json'
[IO.File]::WriteAllText(
    $signaturePath,
    ($signatureEnvelope | ConvertTo-Json -Depth 8 -Compress),
    [Text.UTF8Encoding]::new($false))

function Get-TextSha256([string] $Text) {
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes($Text)
    [Convert]::ToHexString(
        [Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}

function Invoke-EvidenceGate([string] $Name, [string] $ScriptName) {
    $output = @(& (Join-Path $PSScriptRoot $ScriptName) *>&1)
    if ($LASTEXITCODE -ne 0 -or $output.Count -eq 0) {
        throw "$Name failed: $($output -join [Environment]::NewLine)"
    }
    Get-TextSha256 ($output -join "`n")
}

$releaseProject = Join-Path $root `
    'src\AgentAccess.Release\AgentAccess.Release.csproj'
$verificationStateRoot = Join-Path $OutputRoot (
    '.release-verification-' + [Guid]::NewGuid().ToString('N'))
$verificationProductRoot = $verificationStateRoot + '.product'
New-Item -ItemType Directory -Path $verificationStateRoot -Force | Out-Null
try {
    if ($policy.profile -eq 'production') {
        $initializeArguments = @(
            'run', '--project', $releaseProject,
            '-c', 'Release', '--no-build', '--no-restore', '--',
            'initialize-trust-state',
            (Join-Path $verificationStateRoot 'release-trust'),
            $trustFiles['release-policy-authority.json'],
            $trustFiles['production-signer-policy-envelope.json'])
        if ($trustFiles.Contains('signer-revocation.json')) {
            $initializeArguments += $trustFiles['signer-revocation.json']
        }
        $initializationOutput = @(& dotnet @initializeArguments 2>&1)
        if ($LASTEXITCODE -ne 0) {
            throw "Production trust-state initialization failed: $($initializationOutput -join [Environment]::NewLine)"
        }
    }
    $verificationOutput = & dotnet run --project $releaseProject `
        -c Release --no-build --no-restore -- verify-package `
        $bundleRoot (Join-Path $bundleRoot 'signer-policy.json') `
        $verificationStateRoot 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Canonical package verification failed: $($verificationOutput -join [Environment]::NewLine)"
    }
    $verification = ($verificationOutput -join "`n") |
        ConvertFrom-Json -AsHashtable -NoEnumerate
}
finally {
    foreach ($temporaryRoot in @(
        $verificationStateRoot,
        $verificationProductRoot)) {
        if (Test-Path -LiteralPath $temporaryRoot) {
            $resolvedTemporary = [IO.Path]::GetFullPath($temporaryRoot)
            if (-not $resolvedTemporary.StartsWith(
                    $OutputRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar,
                    [StringComparison]::OrdinalIgnoreCase)) {
                throw 'The verification cleanup target escaped the output root.'
            }
            Remove-Item -LiteralPath $resolvedTemporary -Recurse -Force
        }
    }
}

$evidenceHashes = [ordered]@{
    releaseBuild = Get-TextSha256 ($build -join "`n")
    packageVerification = Get-TextSha256 ($verificationOutput -join "`n")
    releaseTrust = Invoke-EvidenceGate `
        'Release trust evidence' 'release-trust-self-test.ps1'
    publicContract = Invoke-EvidenceGate `
        'Public contract evidence' 'public-repository-contract-self-test.ps1'
    sourceEvidence = Invoke-EvidenceGate `
        'Source evidence' 'installation-source-evidence-check.ps1'
}

$metadataRoot = Join-Path $OutputRoot "$bundleName.release"
if (Test-Path -LiteralPath $metadataRoot) {
    $metadataItem = Get-Item -LiteralPath $metadataRoot -Force
    if ($metadataItem.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'The existing release metadata output is a reparse point.'
    }
    Remove-Item -LiteralPath $metadataRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $metadataRoot -Force | Out-Null

$dotnetSdkVersion = (& dotnet --version 2>&1).Trim()
if ($LASTEXITCODE -ne 0 -or
    $dotnetSdkVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') {
    throw 'The exact .NET SDK identity could not be resolved.'
}
$provenanceInputPath = Join-Path $metadataRoot '.provenance.input.tmp'
$provenancePath = Join-Path $metadataRoot 'provenance.json'
$timestampSignerIdentity = if ($policy.profile -eq 'production') {
    [string]$verification.timestampSignerIdentity
}
else {
    $null
}
$trustedTimestampUtc = if ($policy.profile -eq 'production') {
    [string]$verification.trustedSigningTimeUtc
}
else {
    $null
}
$provenance = [ordered]@{
    schemaVersion = '1.0'
    builderId = 'agentaccess-private-bundle-builder-v1'
    sourceCommitSha = $sourceSha
    sourceTreeClean = $true
    branchAheadCount = $branchAheadCount
    branchBehindCount = $branchBehindCount
    productVersion = $productVersion
    architecture = $Architecture
    packageId = $packageId
    manifestSha256 = $manifestHash
    sbomSha256 = [string]$manifest.sbomSha256
    signerProfile = [string]$policy.profile
    signerPolicyId = [string]$policy.policyId
    signerCertificateThumbprint = [string]$verification.signerIdentity
    timestampSignerCertificateThumbprint = $timestampSignerIdentity
    timestampUtc = $trustedTimestampUtc
    compatibilityVersion = $CompatibilityVersion
    stateMigrationVersion = $StateMigrationVersion
    minimumRollbackVersion = $MinimumRollbackVersion
    buildOperatingSystem = 'windows'
    dotnetSdkVersion = $dotnetSdkVersion
    createdAtUtc = $createdAtUtc.ToString('O')
}
[IO.File]::WriteAllText(
    $provenanceInputPath,
    ($provenance | ConvertTo-Json -Depth 12 -Compress),
    [Text.UTF8Encoding]::new($false))
try {
    $provenanceOutput = & dotnet run --project $releaseProject `
        -c Release --no-build --no-restore -- canonicalize-provenance `
        $provenanceInputPath $provenancePath 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Provenance canonicalization failed: $($provenanceOutput -join [Environment]::NewLine)"
    }
}
finally {
    if (Test-Path -LiteralPath $provenanceInputPath) {
        Remove-Item -LiteralPath $provenanceInputPath -Force
    }
}
$provenanceHash = Get-Sha256 $provenancePath

Compress-Archive -LiteralPath $bundleRoot -DestinationPath $archivePath `
    -CompressionLevel Optimal
$archiveHash = Get-Sha256 $archivePath

$promotionState = if ($policy.profile -eq 'production') {
    'verified'
}
else {
    'developmentSigned'
}
$knownLimitations = @(
    'private-candidate',
    'arm64-not-supported',
    'windows-environment-matrix-partial')
if ($policy.profile -eq 'development') {
    $knownLimitations += 'production-certificate-owner-decision-pending'
}
$checks = @($evidenceHashes.GetEnumerator() | ForEach-Object {
    [ordered]@{
        name = $_.Key
        passed = $true
        evidenceSha256 = $_.Value
    }
})
$promotionInputPath = Join-Path $metadataRoot '.promotion.input.tmp'
$promotionEvidencePath = Join-Path $metadataRoot 'promotion-evidence.json'
$promotionPath = Join-Path $metadataRoot 'promotion.json'
$promotion = [ordered]@{
    schemaVersion = '1.0'
    state = $promotionState
    sourceCommitSha = $sourceSha
    sourceTreeClean = $true
    branchAheadCount = $branchAheadCount
    branchBehindCount = $branchBehindCount
    productVersion = $productVersion
    architecture = $Architecture
    packageId = $packageId
    archiveSha256 = $archiveHash
    manifestSha256 = $manifestHash
    sbomSha256 = [string]$manifest.sbomSha256
    provenanceSha256 = $provenanceHash
    signerProfile = [string]$policy.profile
    signerPolicyId = [string]$policy.policyId
    signerCertificateThumbprint = [string]$verification.signerIdentity
    timestampSignerCertificateThumbprint = $timestampSignerIdentity
    timestampUtc = $trustedTimestampUtc
    compatibilityVersion = $CompatibilityVersion
    stateMigrationVersion = $StateMigrationVersion
    minimumRollbackVersion = $MinimumRollbackVersion
    checks = $checks
    knownLimitations = $knownLimitations
    ownerApprovalReference = $null
    createdAtUtc = $createdAtUtc.ToString('O')
}
$productionTrustDecision = if ($policy.profile -eq 'production') {
    $verification.releaseTrust
}
else {
    $null
}
$promotionEvidence = [ordered]@{
    sourceCommitSha = $sourceSha
    sourceTreeClean = $true
    branchAheadCount = $branchAheadCount
    branchBehindCount = $branchBehindCount
    productVersion = $productVersion
    architecture = $Architecture
    packageId = $packageId
    archiveSha256 = $archiveHash
    manifestSha256 = $manifestHash
    sbomSha256 = [string]$manifest.sbomSha256
    provenanceSha256 = $provenanceHash
    signerProfile = [string]$policy.profile
    signerPolicyId = [string]$policy.policyId
    signerCertificateThumbprint = [string]$verification.signerIdentity
    timestampSignerCertificateThumbprint = $timestampSignerIdentity
    timestampUtc = $trustedTimestampUtc
    compatibilityVersion = $CompatibilityVersion
    stateMigrationVersion = $StateMigrationVersion
    minimumRollbackVersion = $MinimumRollbackVersion
    productionTrustDecision = $productionTrustDecision
}
[IO.File]::WriteAllText(
    $promotionInputPath,
    ($promotion | ConvertTo-Json -Depth 20 -Compress),
    [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText(
    $promotionEvidencePath,
    ($promotionEvidence | ConvertTo-Json -Depth 20 -Compress),
    [Text.UTF8Encoding]::new($false))
try {
    $promotionOutput = & dotnet run --project $releaseProject `
        -c Release --no-build --no-restore -- evaluate-promotion `
        $promotionInputPath $promotionEvidencePath $promotionPath 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Promotion dry-run failed: $($promotionOutput -join [Environment]::NewLine)"
    }
}
finally {
    if (Test-Path -LiteralPath $promotionInputPath) {
        Remove-Item -LiteralPath $promotionInputPath -Force
    }
}
$promotionHash = Get-Sha256 $promotionPath
[IO.File]::WriteAllText(
    (Join-Path $metadataRoot 'promotion-dry-run.json'),
    ($promotionOutput -join "`n"),
    [Text.UTF8Encoding]::new($false))

$checksumLines = @(
    "$archiveHash  $bundleName.zip",
    "$manifestHash  release.manifest.json",
    "$($manifest.sbomSha256)  sbom.spdx.json",
    "$provenanceHash  provenance.json",
    "$promotionHash  promotion.json")
[IO.File]::WriteAllText(
    (Join-Path $metadataRoot 'checksums.sha256'),
    ($checksumLines -join "`n") + "`n",
    [Text.UTF8Encoding]::new($false))

$releaseNotes = @"
# AgentAccess $productVersion private candidate

- State: $promotionState
- Architecture: $Architecture (arm64 is not supported by this candidate)
- Package ID: $packageId
- Source commit: $sourceSha
- Trust profile: $($policy.profile)
- Publication: not authorized

This private candidate does not select a license, change repository visibility,
create a tag or release, enable hosted CI, or claim production/public readiness.
See promotion.json for exact identities and known limitations.
"@
[IO.File]::WriteAllText(
    (Join-Path $metadataRoot 'RELEASE_NOTES.md'),
    $releaseNotes,
    [Text.UTF8Encoding]::new($false))
$verificationInstructions = @"
# Verify this private candidate

1. Recompute SHA-256 values for the archive, manifest, SBOM, provenance, and
   promotion record and compare them with checksums.sha256.
2. Extract the archive into a new directory without modifying its contents.
3. For production, run AgentAccess.Release initialize-trust-state with the
   authenticated local authority, policy, and optional revocation inputs.
4. Run AgentAccess.Release verify-package with the extracted bundle root,
   signer-policy.json, and that isolated verification-state directory.
5. Confirm the reported product version, package ID, architecture, signer,
   timestamp identity when production-signed, and release-trust code match
   promotion.json.
5. Treat developmentSigned as nonproduction. Owner approval and publication
   are separate decisions and are never inferred from these files.
"@
[IO.File]::WriteAllText(
    (Join-Path $metadataRoot 'VERIFY.md'),
    $verificationInstructions,
    [Text.UTF8Encoding]::new($false))

$allBundleFiles = @(Get-ChildItem -LiteralPath $bundleRoot -File -Recurse)
$bundleSummary = [ordered]@{
    bundleDirectory = $bundleName
    archiveFile = "$bundleName.zip"
    metadataDirectory = "$bundleName.release"
    sourceCommitSha = $sourceSha
    branchAheadCount = $branchAheadCount
    branchBehindCount = $branchBehindCount
    archiveSha256 = $archiveHash
    productVersion = $productVersion
    packageId = $packageId
    architecture = $Architecture
    signerPolicyId = [string]$policy.policyId
    signerProfile = [string]$policy.profile
    signerSubject = $certificate.Subject
    signerThumbprint = $normalizedThumbprint
    signatureAlgorithm = 'rsaSha256'
    manifestSha256 = $manifestHash
    sbomPath = 'sbom.spdx.json'
    sbomSha256 = $manifest.sbomSha256
    provenanceSha256 = $provenanceHash
    promotionSha256 = $promotionHash
    promotionState = $promotionState
    timestampSignerThumbprint = $timestampSignerIdentity
    trustedTimestampUtc = $trustedTimestampUtc
    files = $allBundleFiles.Count
    bytes = [long]($allBundleFiles | Measure-Object Length -Sum).Sum
}
Write-Host "PASS canonical private signed $version bundle and promotion dry-run produced"
Write-Output ($bundleSummary | ConvertTo-Json -Depth 6)
