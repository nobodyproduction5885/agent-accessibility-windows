[CmdletBinding()]
param(
    [string] $Url = 'http://127.0.0.1:8766',
    [Parameter(Mandatory)]
    [string] $ClientId,
    [Parameter(Mandatory)]
    [string] $Secret
)

$ErrorActionPreference = 'Stop'
$uri = $null
if (-not [Uri]::TryCreate($Url, [UriKind]::Absolute, [ref]$uri) -or
    $uri.Scheme -notin @('http', 'https') -or
    -not $uri.IsLoopback) {
    throw 'URL must be loopback HTTP(S).'
}

$root = Split-Path -Parent $PSScriptRoot
$env:AGENTACCESS_SECURE_URL = $Url
$env:AGENTACCESS_APPROVER_CLIENT_ID = $ClientId
$env:AGENTACCESS_APPROVER_SECRET = $Secret

Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.ApprovalDesk\AgentAccess.ApprovalDesk.csproj
    if ($LASTEXITCODE -ne 0) {
        throw 'AgentAccess Approval Desk exited with a failure.'
    }
} finally {
    Remove-Item Env:\AGENTACCESS_APPROVER_SECRET -ErrorAction SilentlyContinue
    Pop-Location
}
