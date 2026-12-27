[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Get-SourceText([string] $Directory) {
    $files = Get-ChildItem $Directory -Filter '*.cs' -File -Recurse |
        Sort-Object FullName
    return ($files | ForEach-Object {
        Get-Content $_.FullName -Raw
    }) -join "`n"
}

$contracts = Get-Content (
    Join-Path $root 'src\AgentAccess.Authorization\AuthorizationContracts.cs') -Raw
$runtime = Get-SourceText (
    Join-Path $root 'src\AgentAccess.Authorization')
$secureApi = Get-SourceText (
    Join-Path $root 'src\AgentAccess.SecureApi')
$endpoints = $secureApi
$secureSupport = $secureApi
$approvalDesk = Get-Content (
    Join-Path $root 'src\AgentAccess.ApprovalDesk\MainWindow.xaml.cs') -Raw
$admin = Get-Content (
    Join-Path $root 'src\AgentAccess.Admin\Program.cs') -Raw
$package = Get-Content (
    Join-Path $root 'scripts\package-source.ps1') -Raw
$manifest = Get-Content (
    Join-Path $root 'scripts\generate-manifest.ps1') -Raw
$gitignore = Get-Content (Join-Path $root '.gitignore') -Raw

foreach ($required in @(
    'Rfc2898DeriveBytes.Pbkdf2',
    'FixedTimeEquals',
    'DENY_GRANT_MATCHED',
    'AgentAccessApprovalQueue',
    'BoundedIdempotencyStore',
    'UiActionPostconditionEvaluator',
    'RotatingJsonlAuditSink',
    'AgentAccessAuthenticationLimiter',
    'RotateClientSecret',
    'AuditStreamId',
    'DurableSinkHealthy',
    'AUDIT_SINK_WRITE_FAILED',
    'The established authorization store is missing',
    'requesting client cannot approve or deny its own request',
    'full of pending requests',
    'full of in-progress requests',
    'DummyCredential',
    'record.Completed && record.ExpiresAtUtc <= now',
    'NormalizeDisplayTarget',
    'Authorization store path must use the .json extension',
    'Audit path must use the .jsonl extension')) {
    if ($runtime -notmatch [Regex]::Escape($required)) {
        throw "Authorization runtime guard '$required' is missing."
    }
}

if ($contracts -notmatch 'AgentAccessClientSummary' -or
    $contracts -match 'AgentAccessClientSummary\([\s\S]*SecretHash') {
    throw 'Client summary contract may expose credential material.'
}

if ($contracts -notmatch 'AgentAccessAuditEvent' -or
    $contracts -match 'AgentAccessAuditEvent\([\s\S]{0,800}WindowTitle' -or
    $contracts -match 'AgentAccessAuditEvent\([\s\S]{0,800}ElementName') {
    throw 'Durable audit contract contains forbidden UI display fields.'
}

if ($secureApi -notmatch 'Secure API accepts loopback HTTP\(S\) only' -or
    $secureApi -match '0\.0\.0\.0' -or
    $secureApi -match 'ListenAnyIP') {
    throw 'Secure API loopback-only guard is missing or weakened.'
}

foreach ($required in @(
    'IDEMPOTENCY_KEY_REQUIRED',
    'OPERATOR_APPROVAL_REQUIRED',
    'registryState.Invalidate',
    'UiActionPostconditionEvaluator.Evaluate',
    'idempotency.Inspect',
    'IDEMPOTENCY_REPLAY_TARGET_EXPIRED',
    'ACTION_OUTCOME_UNKNOWN',
    'SELF_APPROVAL_REJECTED',
    'CLIENT_SECRET_ROTATED',
    'APPROVAL_CAPACITY_EXHAUSTED')) {
    if ($endpoints -notmatch [Regex]::Escape($required)) {
        throw "Secure action boundary '$required' is missing."
    }
}

if ($endpoints -notmatch (
        'new SecureUiActionResponse\(' +
        '[\s\S]{0,400}\bresult,\s*null,\s*null,\s*postcondition')) {
    throw 'Secure action responses may expose a verification snapshot or diff.'
}

foreach ($required in @(
    'AUTHENTICATION_GLOBAL_RATE_LIMIT',
    'AUTHENTICATION_IDENTITY_RATE_LIMIT',
    'Retry-After')) {
    if (($runtime + "`n" + $secureSupport) -notmatch [Regex]::Escape($required)) {
        throw "Authentication pressure guard '$required' is missing."
    }
}


if ($approvalDesk -notmatch 'Secure API URL must be loopback HTTP\(S\)' -or
    $approvalDesk -notmatch 'IPAddress\.IsLoopback') {
    throw 'Approval Desk loopback-only credential destination guard is missing.'
}

if ($admin -notmatch 'token\.Any\(char\.IsDigit\)') {
    throw 'Admin capability parsing may accept numeric enum values.'
}

if ($approvalDesk -match 'File\.Write' -or
    $approvalDesk -match 'Properties\.Settings' -or
    $approvalDesk -match 'Save\(') {
    throw 'Approval Desk may persist credentials or approval display state.'
}

foreach ($script in @($package, $manifest)) {
    foreach ($guard in @(
        '.agentaccess',
        "authorization.json",
        '*.jsonl*',
        '*.json.lock',
        '"secretHash"')) {
        if ($script -notmatch [Regex]::Escape($guard)) {
            throw "Source evidence exclusion '$guard' is missing."
        }
    }
}

foreach ($guard in @('*.jsonl*', '*.json.lock')) {
    if ($gitignore -notmatch [Regex]::Escape($guard)) {
        throw "Git exclusion '$guard' is missing."
    }
}

$forbidden = @(
    'Process.Start\(',
    'cmd\.exe',
    'powershell\.exe',
    'RemoveAllEventHandlers',
    'http://0\.0\.0\.0',
    'https://0\.0\.0\.0')
$source = $contracts + "`n" + $runtime + "`n" + $secureApi + "`n" +
    $secureSupport + "`n" + $endpoints + "`n" + $approvalDesk + "`n" + $admin
foreach ($pattern in $forbidden) {
    if ($source -match $pattern) {
        throw "Forbidden authorization-surface pattern '$pattern' found."
    }
}

Write-Host 'PASS hashed client credential and rotation guards'
Write-Host 'PASS bounded failed-authentication guards'
Write-Host 'PASS deny-first scoped grant guards'
Write-Host 'PASS distinct approval, idempotency, postcondition, and registry guards'
Write-Host 'PASS Approval Desk loopback and non-persistence guards'
Write-Host 'PASS Admin strict capability parsing guard'
Write-Host 'PASS redacted audit contract guards'
Write-Host 'PASS secure loopback binding guard'
Write-Host 'PASS authorization source-package exclusion guards'
Write-Host 'PASS authorization product-boundary scan'
