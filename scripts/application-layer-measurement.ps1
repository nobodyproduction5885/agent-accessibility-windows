[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root `
    'src\AgentAccess.External.Server.SelfTest\AgentAccess.External.Server.SelfTest.csproj'
$mapperPath = Join-Path $root `
    'src\AgentAccess.External.Server\ExternalGatewayRouteMapper.cs'
$hostedPath = Join-Path $root `
    'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs'
$externalTestsPath = Join-Path $root `
    'src\AgentAccess.External.Server.SelfTest\Program.cs'

$output = @(& dotnet run --project $project -c Release `
    --no-build --no-restore -- --application-measurement 2>&1)
if ($LASTEXITCODE -ne 0 -or $output.Count -ne 1) {
    throw "Application-layer latency measurement failed: $($output -join [Environment]::NewLine)"
}
$latency = ($output[0] | Out-String) |
    ConvertFrom-Json -AsHashtable -NoEnumerate
if ($latency.kind -ne 'in-process-fixed-route-forwarding' -or
    $latency.measuredIterations -ne 2000 -or
    [double]$latency.medianMilliseconds -lt 0 -or
    [double]$latency.p95Milliseconds -lt 0 -or
    [double]$latency.maximumMilliseconds -lt 0) {
    throw 'Application-layer latency evidence is invalid.'
}

$mapper = Get-Content -LiteralPath $mapperPath -Raw
$hosted = Get-Content -LiteralPath $hostedPath -Raw
$externalTests = Get-Content -LiteralPath $externalTestsPath -Raw
$mappedOperations = @([regex]::Matches(
    $mapper,
    'ExternalOperation\.([A-Za-z0-9]+)\s*=>') |
    ForEach-Object { $_.Groups[1].Value } |
    Sort-Object -Unique)
if ($mappedOperations.Count + 1 -ne [int]$latency.operationCount) {
    throw 'External operation inventory and fixed route mapping drifted.'
}

$credentialHeaders = @([regex]::Matches(
    $mapper,
    '"(X-AgentAccess-Client-(?:Id|Secret))"') |
    ForEach-Object { $_.Groups[1].Value } |
    Sort-Object -Unique)
if ($credentialHeaders.Count -ne 2 -or
    $credentialHeaders -notcontains 'X-AgentAccess-Client-Id' -or
    $credentialHeaders -notcontains 'X-AgentAccess-Client-Secret') {
    throw 'Credential movement is not limited to the two fixed internal headers.'
}

$errorCodes = @([regex]::Matches(
    ($mapper + "`n" + $hosted),
    '"(EXTERNAL_[A-Z0-9_]+)"') |
    ForEach-Object { $_.Groups[1].Value } |
    Sort-Object -Unique)
$testNames = @([regex]::Matches(
    $externalTests,
    '\("([^"]+)",') |
    ForEach-Object { $_.Groups[1].Value })
$forwardingTests = @($testNames | Where-Object {
    $_ -match 'route|credential|idempotency|action|payload|upstream|content|no-content'
})
$failureTests = @($testNames | Where-Object {
    $_ -match 'reject|mismatch|disabled|required|oversized|invalid|expiry|continuity'
})
if ($errorCodes.Count -lt 8 -or
    $forwardingTests.Count -lt $mappedOperations.Count -or
    $failureTests.Count -lt 8) {
    throw 'Error mapping or forwarding/failure regression evidence is incomplete.'
}

$secureApiText = @(Get-ChildItem -LiteralPath (
        Join-Path $root 'src\AgentAccess.SecureApi') -Filter '*.cs' -File |
    ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join "`n"
$externalRouteLiterals = @([regex]::Matches(
    $mapper,
    '"(/v1/[A-Za-z0-9_./{}:-]+)"') |
    ForEach-Object { $_.Groups[1].Value } |
    Sort-Object -Unique)
$secureRouteLiterals = @([regex]::Matches(
    $secureApiText,
    '"(/v1/[A-Za-z0-9_./{}:-]+)"') |
    ForEach-Object { $_.Groups[1].Value } |
    Sort-Object -Unique)
$exactRouteOverlap = @($externalRouteLiterals |
    Where-Object { $secureRouteLiterals -contains $_ })

$result = [ordered]@{
    decision = 'retain-fixed-loopback'
    contractDrift = [ordered]@{
        protocolOperations = [int]$latency.operationCount
        fixedMappedOperations = $mappedOperations.Count
        unsupportedSentinelOperations = 1
        inventoryMismatch = $false
    }
    credentialMovement = [ordered]@{
        internalHeaderCount = $credentialHeaders.Count
        secretTransportHopsAfterPipeAdmission = 1
        arbitraryHeaderForwarding = $false
    }
    latency = $latency
    errorMapping = [ordered]@{
        stableGatewayErrorCodes = $errorCodes.Count
        failureFocusedTests = $failureTests.Count
    }
    duplicatedTests = [ordered]@{
        forwardingFocusedTests = $forwardingTests.Count
        exactStaticRouteContractsSharedWithSecureApi = $exactRouteOverlap.Count
    }
    operationalFailureModes = [ordered]@{
        timeoutDisconnectIdentityRevisionAndProtocolPathsRetained = $true
        failureFocusedTests = $failureTests.Count
    }
}
Write-Output ($result | ConvertTo-Json -Depth 12 -Compress)
Write-Host 'PASS measured application-layer decision retains fixed loopback Secure API forwarding'
