[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [long]$Handle,

    [string]$BaseUrl = 'http://127.0.0.1:8765',

    [ValidateRange(1, 10)]
    [int]$RefreshCount = 3
)

$ErrorActionPreference = 'Stop'
$base = $BaseUrl.TrimEnd('/')
$explicit = Invoke-RestMethod `
    -Method Post `
    -Uri "$base/v1/snapshots/window/$Handle"
$expectedRegistry = [string]$explicit.snapshot.id
if ([string]::IsNullOrWhiteSpace($expectedRegistry)) {
    throw 'Explicit snapshot response did not contain a snapshot ID.'
}

$rootBefore = Invoke-RestMethod -Uri "$base/"
if ($rootBefore.activeRegistrySnapshotId -ne $expectedRegistry) {
    throw 'Explicit capture did not publish the expected action registry.'
}

$body = @{
    schemaVersion = '1.1'
    nativeWindowHandle = $Handle
    debounceMs = 120
    captureTimeoutMs = 5000
    journalCapacity = 256
    snapshotCapacity = 10
    signalCapacity = 64
    maxConsecutiveFailures = 3
} | ConvertTo-Json
$session = $null

try {
    $session = Invoke-RestMethod `
        -Method Post `
        -Uri "$base/v1/observations" `
        -ContentType 'application/json' `
        -Body $body

    Start-Sleep -Milliseconds 500
    for ($index = 0; $index -lt $RefreshCount; $index++) {
        Invoke-RestMethod `
            -Method Post `
            -Uri "$base/v1/observations/$($session.sessionId)/refresh" | Out-Null
        Start-Sleep -Milliseconds 300
    }

    $status = Invoke-RestMethod -Uri "$base/v1/observations/$($session.sessionId)"
    if ($status.metrics.capturesSucceeded -lt 1) {
        throw 'Observation session did not produce a snapshot.'
    }

    $rootAfter = Invoke-RestMethod -Uri "$base/"
    if ($rootAfter.activeRegistrySnapshotId -ne $expectedRegistry) {
        throw "Observation replaced the action registry. Expected '$expectedRegistry'; found '$($rootAfter.activeRegistrySnapshotId)'."
    }

    [pscustomobject]@{
        SessionId = $session.sessionId
        ObservationCaptures = $status.metrics.capturesSucceeded
        ExpectedRegistrySnapshotId = $expectedRegistry
        ActualRegistrySnapshotId = $rootAfter.activeRegistrySnapshotId
        Isolated = $true
    }
}
finally {
    if ($null -ne $session -and -not [string]::IsNullOrWhiteSpace($session.sessionId)) {
        try {
            Invoke-RestMethod `
                -Method Delete `
                -Uri "$base/v1/observations/$($session.sessionId)" | Out-Null
        }
        catch {
            Write-Warning "Observation cleanup failed: $($_.Exception.Message)"
        }
    }
}
