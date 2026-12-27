[CmdletBinding()]
param(
    [string] $BaseUrl = 'http://127.0.0.1:8765',
    [string] $WindowTitle = 'AgentAccess Sample Target'
)

$ErrorActionPreference = 'Stop'

$health = Invoke-RestMethod "$BaseUrl/v1/health"
if ($health.status -ne 'ok') { throw 'Health endpoint did not return ok.' }
if ($health.actionsEnabled) { throw 'Read-only smoke expects actions to be disabled.' }

$windows = Invoke-RestMethod "$BaseUrl/v1/windows"
if (-not ($windows | Where-Object { $_.title -like "*$WindowTitle*" })) {
    throw "The sample target window '$WindowTitle' was not found."
}

$encodedTitle = [Uri]::EscapeDataString($WindowTitle)
$capture = Invoke-RestMethod -Method Post "$BaseUrl/v1/snapshots/match?title=$encodedTitle"
if (-not $capture.snapshot.id) { throw 'Snapshot ID missing.' }
if ($capture.snapshot.schemaVersion -ne '1.0') { throw 'Unexpected snapshot schema version.' }
if ($capture.snapshot.elements.Count -lt 8) { throw 'Snapshot contains too few elements for the synthetic target.' }
if ($capture.snapshot.elements | Where-Object { $_.state.password -and $null -ne $_.value }) {
    throw 'A password element exposed a value.'
}
if (($capture.snapshot | ConvertTo-Json -Depth 100) -match '(?i)(?:NaN|Infinity)') {
    throw 'A native snapshot exposed a non-finite provider number.'
}

$tree = Invoke-WebRequest "$BaseUrl/v1/snapshots/$($capture.snapshot.id)/tree"
if ($tree.Content.Length -lt 50) { throw 'Tree endpoint returned an unexpectedly short response.' }

$focusTarget = $capture.snapshot.elements | Where-Object {
    $_.supportedActions -contains 'focus'
} | Select-Object -First 1
if (-not $focusTarget) { throw 'No focusable semantic target was captured.' }

$previewBody = @{
    schemaVersion = '1.0'
    snapshotId = $capture.snapshot.id
    elementId = $focusTarget.id
    action = 'focus'
    confirmed = $false
} | ConvertTo-Json
$preview = Invoke-RestMethod -Method Post -ContentType 'application/json' `
    -Body $previewBody "$BaseUrl/v1/actions/preview"
if ($preview.decision.decision -ne 'deny') {
    throw 'Action preview should be denied while global actions are disabled.'
}

Write-Host 'PASS health (read-only mode)'
Write-Host "PASS window discovery ($($windows.Count) windows)"
Write-Host "PASS capture $($capture.snapshot.id) elements=$($capture.snapshot.elements.Count)"
Write-Host 'PASS password-value redaction'
Write-Host 'PASS finite native numeric state'
Write-Host 'PASS snapshot tree'
Write-Host 'PASS disabled-action policy preview'
