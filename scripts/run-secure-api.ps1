[CmdletBinding()]
param(
    [string] $Url = 'http://127.0.0.1:8766',
    [string] $Store,
    [string] $AuditPath,
    [switch] $DisableDurableAudit,
    [switch] $EnableActions,
    [ValidateRange(0, 5000)]
    [int] $SettleMs = 100
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:AGENTACCESS_SECURE_URLS = $Url
$env:AGENTACCESS_ACTION_SETTLE_MS = $SettleMs.ToString(
    [Globalization.CultureInfo]::InvariantCulture)
$env:AGENTACCESS_SECURE_ENABLE_ACTIONS = if ($EnableActions) { '1' } else { '0' }

if (-not [string]::IsNullOrWhiteSpace($Store)) {
    $env:AGENTACCESS_AUTH_STORE = $Store
} else {
    Remove-Item Env:\AGENTACCESS_AUTH_STORE -ErrorAction SilentlyContinue
}

if ($DisableDurableAudit) {
    $env:AGENTACCESS_AUDIT_PATH = ''
} elseif (-not [string]::IsNullOrWhiteSpace($AuditPath)) {
    $env:AGENTACCESS_AUDIT_PATH = $AuditPath
} else {
    Remove-Item Env:\AGENTACCESS_AUDIT_PATH -ErrorAction SilentlyContinue
}

Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.SecureApi\AgentAccess.SecureApi.csproj
    if ($LASTEXITCODE -ne 0) {
        throw 'AgentAccess secure API exited with a failure.'
    }
} finally {
    Pop-Location
}
