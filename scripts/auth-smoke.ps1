[CmdletBinding()]
param(
    [string] $Url = 'http://127.0.0.1:8766',
    [Parameter(Mandatory)]
    [string] $ClientId,
    [Parameter(Mandatory)]
    [string] $Secret,
    [long] $Handle
)

$ErrorActionPreference = 'Stop'
$uri = $null
if (-not [Uri]::TryCreate($Url, [UriKind]::Absolute, [ref]$uri) -or
    $uri.Scheme -notin @('http', 'https') -or
    -not $uri.IsLoopback) {
    throw 'URL must be loopback HTTP(S).'
}

$base = $Url.TrimEnd('/')
$headers = @{
    'X-AgentAccess-Client-Id' = $ClientId
    'X-AgentAccess-Client-Secret' = $Secret
}

$health = Invoke-RestMethod "$base/v1/health"
if ($health.status -ne 'ok') {
    throw 'Secure API health endpoint did not return ok.'
}

try {
    Invoke-WebRequest "$base/v1/windows" -ErrorAction Stop | Out-Null
    throw 'Unauthenticated windows request unexpectedly succeeded.'
} catch {
    if ([int]$_.Exception.Response.StatusCode -ne 401) { throw }
}

$who = Invoke-RestMethod "$base/v1/authorization/whoami" -Headers $headers
if ($who.principal.clientId -ne $ClientId) {
    throw 'whoami returned a different client.'
}

$windows = @(Invoke-RestMethod "$base/v1/windows" -Headers $headers)
if ($Handle -gt 0) {
    $capture = Invoke-RestMethod `
        -Method Post `
        -Uri "$base/v1/snapshots/window/$Handle" `
        -Headers $headers
    if ($capture.snapshot.window.nativeWindowHandle -ne $Handle) {
        throw 'Secure snapshot capture returned another handle.'
    }
}

Write-Host "PASS secure authentication smoke ($($windows.Count) authorized windows)"
