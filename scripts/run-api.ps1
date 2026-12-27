[CmdletBinding()]
param(
    [string] $Url = 'http://127.0.0.1:8765',
    [switch] $EnableActions,
    [string] $Token,
    [ValidateRange(0, 5000)]
    [int] $SettleMs = 100
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:AGENTACCESS_URLS = $Url
$env:AGENTACCESS_ACTION_SETTLE_MS = $SettleMs.ToString([Globalization.CultureInfo]::InvariantCulture)

if ($EnableActions) {
    if ([string]::IsNullOrWhiteSpace($Token) -or $Token.Length -lt 32) {
        throw 'Use -Token with at least 32 characters when -EnableActions is supplied.'
    }
    $env:AGENTACCESS_ENABLE_ACTIONS = '1'
    $env:AGENTACCESS_API_TOKEN = $Token
} else {
    $env:AGENTACCESS_ENABLE_ACTIONS = '0'
    Remove-Item Env:\AGENTACCESS_API_TOKEN -ErrorAction SilentlyContinue
}

Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.Api\AgentAccess.Api.csproj
    if ($LASTEXITCODE -ne 0) { throw 'AgentAccess API exited with a failure.' }
} finally {
    Pop-Location
}
