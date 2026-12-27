[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$required = @(
    'src\AgentAccess.Windows\UiaActionBroker.cs',
    'src\AgentAccess.Windows\UiaElementRegistry.cs',
    'src\AgentAccess.Windows\BackgroundSafeUiaActionClient.cs',
    'src\AgentAccess.Windows\AgentAccess.Windows.csproj',
    'src\AgentAccess.Provider.Supervisor\ProviderSupervisor.cs',
    'src\AgentAccess.SecureApi\SecureAgentAccessEndpoints.Execution.cs',
    'src\AgentAccess.Provider.RuntimeSelfTest\Program.cs',
    'THIRD_PARTY_NOTICES.md')
foreach ($relative in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) {
        throw "Required background-action safety source is missing: $relative"
    }
}

$broker = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Windows\UiaActionBroker.cs') -Raw
$registry = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Windows\UiaElementRegistry.cs') -Raw
$native = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Windows\BackgroundSafeUiaActionClient.cs') -Raw
$project = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Windows\AgentAccess.Windows.csproj') -Raw
$supervisor = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Provider.Supervisor\ProviderSupervisor.cs') -Raw
$secure = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.SecureApi\SecureAgentAccessEndpoints.Execution.cs') -Raw
$runtimeTests = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Provider.RuntimeSelfTest\Program.cs') -Raw

if (-not $project.Contains(
        'Interop.UIAutomationClient" Version="[10.19041.0]"',
        [StringComparison]::Ordinal)) {
    throw 'The native UI Automation interop dependency is not exact-pinned.'
}

foreach ($marker in @(
    'new UIA.CUIAutomation8()',
    'IUIAutomation2',
    'automation2.AutoSetFocus = 0',
    'AUTO_FOCUS_DISABLE_FAILED',
    'FOREGROUND_CHANGED',
    'ForegroundMutationMonitor',
    'FindExactElement',
    'MaxAncestorDepth',
    'ACTION_OUTCOME_UNKNOWN')) {
    if (-not $native.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Background-safe native action client is missing required boundary: $marker"
    }
}

foreach ($managedMutation in @(
    'InvokePattern',
    'ValuePattern',
    'RangeValuePattern',
    'TogglePattern',
    'SelectionItemPattern',
    'ExpandCollapsePattern',
    'ScrollPattern')) {
    if ($broker.Contains($managedMutation, [StringComparison]::Ordinal)) {
        throw "Managed UIA mutation returned to UiaActionBroker: $managedMutation"
    }
}

if (-not $broker.Contains(
        'request.Action == UiActionKind.Focus',
        [StringComparison]::Ordinal) -or -not $broker.Contains(
        'PrepareNativeAsync',
        [StringComparison]::Ordinal)) {
    throw 'Focus and background-safe mutation routes are not explicitly separated.'
}

foreach ($marker in @(
    'HasStableMutationIdentity',
    'RuntimeId',
    'ProcessId',
    'NativeWindowHandle')) {
    if (-not $registry.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Action registry lacks capture-time native identity: $marker"
    }
}

$capture = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Windows\NativeCaptureElement.cs') -Raw
$snapshot = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Windows\UiaSnapshotSource.cs') -Raw
if ($registry.Contains('System.Windows.Automation', [StringComparison]::Ordinal) -or
    -not $registry.Contains('Interop.UIAutomationClient.IUIAutomationElement Element', [StringComparison]::Ordinal) -or
    -not $capture.Contains('if (!actionAuthority)', [StringComparison]::Ordinal) -or
    -not $capture.Contains('ManagedElement.FromHandle(handle)', [StringComparison]::Ordinal) -or
    -not $capture.Contains('Observation capture has no mutation authority.', [StringComparison]::Ordinal) -or
    -not $snapshot.Contains('FromHandle(windowHandle, publishRegistry)', [StringComparison]::Ordinal)) {
    throw 'Native action registry ownership or preserved read-only observation boundary drifted.'
}
if (-not $project.Contains('Compile Remove="Testing/**/*.cs"', [StringComparison]::Ordinal)) {
    throw 'Native test probes crossed the production source boundary.'
}

$monitor = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Windows\ForegroundMutationMonitor.cs') -Raw
$actionWorker = Get-Content -LiteralPath (Join-Path $root 'src\AgentAccess.Action.Worker\ActionWorkerHost.cs') -Raw
$actionClient = Get-Content -LiteralPath (Join-Path $root 'src\AgentAccess.Provider.Worker\ActionWorkerClient.cs') -Raw
$combinedWindows = $broker + "`n" + $native + "`n" + $monitor + "`n" + $capture + $actionWorker + $actionClient
foreach ($forbidden in @(
    'SetForegroundWindow',
    'SendInput',
    'mouse_event',
    'keybd_event',
    'SetCursorPos')) {
    if ($combinedWindows.Contains($forbidden, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Foreground restoration or raw input is forbidden in semantic actions: $forbidden"
    }
}

if (-not ($supervisor.Contains(
        'FOREGROUND_CHANGED',
        [StringComparison]::Ordinal) -or $supervisor.Contains(
        'PROVIDER_FOREGROUND_CHANGED',
        [StringComparison]::Ordinal))) {
    throw 'Provider supervisor does not yet fault/revoke action authority after foreground safety failure.'
}

if (-not $secure.Contains(
        'ACTION_OUTCOME_UNKNOWN',
        [StringComparison]::Ordinal)) {
    throw 'Secure action surface lost conservative unknown-outcome handling.'
}

$requiredTests = @(
    'background action disables UIA automatic focus',
    'background value preserves unrelated foreground',
    'background invoke preserves unrelated foreground',
    'background toggle select expand and scroll preserve foreground',
    'background action rejects replaced target identity',
    'background action bounds scroll ancestry',
    'foreground change faults action authority',
    'background action preserves pointer position',
    'background action redacts provider failures')
foreach ($name in $requiredTests) {
    if (-not $runtimeTests.Contains($name, [StringComparison]::Ordinal)) {
        throw "Required native background-action regression is missing: $name"
    }
}

$runtimeWrapper = Get-Content -LiteralPath (
    Join-Path $root 'scripts\provider-runtime-self-test.ps1') -Raw
$runtimePreflight = Get-Content -LiteralPath (
    Join-Path $root 'scripts\provider-runtime-preflight.ps1') -Raw
foreach ($marker in @(
    'action worker bad-correlation preflight',
    'background value preserves unrelated foreground',
    'background action rejects replaced target identity',
    'background toggle select expand and scroll preserve foreground')) {
    if (-not $runtimePreflight.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Provider runtime preflight lost critical fail-fast gate: $marker"
    }
}
if (-not $runtimeWrapper.Contains(
        "provider-runtime-preflight.ps1",
        [StringComparison]::Ordinal)) {
    throw 'Full provider runtime suite must remain gated by the fail-fast preflight.'
}
$runtimeProgram = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Provider.RuntimeSelfTest\Program.cs') -Raw
$workerSecurityTests = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Provider.RuntimeSelfTest\ActionWorkerSecurityTests.cs') -Raw
$actionFaultTarget = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Action.FaultTarget\Program.cs') -Raw
if (-not $runtimeProgram.Contains(
        'action worker bad-correlation preflight',
        [StringComparison]::Ordinal) -or
    -not $workerSecurityTests.Contains(
        'RunPreflightAsync',
        [StringComparison]::Ordinal) -or
    -not $workerSecurityTests.Contains(
        'expected={expected}; actual={result.ErrorCode',
        [StringComparison]::Ordinal) -or
    -not $workerSecurityTests.Contains(
        'executeReceived={File.Exists(executes)}',
        [StringComparison]::Ordinal) -or
    -not $workerSecurityTests.Contains(
        'desktop={desktopSafety}',
        [StringComparison]::Ordinal) -or
    -not $actionFaultTarget.Contains(
        'action-worker-ready.txt',
        [StringComparison]::Ordinal) -or
    -not $runtimePreflight.Contains(
        '[switch] $WorkerOnly',
        [StringComparison]::Ordinal)) {
    throw 'Focused action-worker preflight phase diagnostics or worker-only execution path are missing.'
}


if (-not $runtimePreflight.Contains(
        'dotnet build $runtimeProject -c Release --no-restore',
        [StringComparison]::Ordinal) -or
    -not $runtimePreflight.Contains(
        '$actionFaultWorker',
        [StringComparison]::Ordinal) -or
    -not $runtimePreflight.Contains(
        'dotnet run --project $runtimeProject -c Release --no-build',
        [StringComparison]::Ordinal)) {
    throw 'Provider runtime preflight must rebuild the exact RuntimeSelfTest and synthetic worker closure before execution.'
}
$preflightIndex = $runtimeWrapper.IndexOf(
    'provider-runtime-preflight.ps1',
    [StringComparison]::Ordinal)
$fullSuiteIndex = $runtimeWrapper.IndexOf(
    'dotnet run --project $runtimeProject -c Release --no-build',
    [StringComparison]::Ordinal)
if ($preflightIndex -lt 0 -or
    $fullSuiteIndex -lt 0 -or
    $preflightIndex -gt $fullSuiteIndex) {
    throw 'Provider runtime full suite must execute only after the fail-fast preflight.'
}

$boundaryAcceptance = Get-Content -LiteralPath (
    Join-Path $root 'src\AgentAccess.Provider.RuntimeSelfTest\BackgroundActionAcceptance.Boundaries.cs') -Raw
if (-not $boundaryAcceptance.Contains(
        'await current.RequireStableWitnessAsync();',
        [StringComparison]::Ordinal) -or
    -not $boundaryAcceptance.Contains(
        'var before = current.Before();',
        [StringComparison]::Ordinal) -or
    $boundaryAcceptance.Contains(
        'var before = original.Before();',
        [StringComparison]::Ordinal)) {
    throw 'Replaced-target acceptance must measure desktop preservation after replacement setup, not across fixture teardown/relaunch.'
}

$qualityWrapper = Get-Content -LiteralPath (
    Join-Path $root 'scripts\quality-background-safe-actions.ps1') -Raw
if (-not $qualityWrapper.Contains(
        "quality-v0.9.ps1",
        [StringComparison]::Ordinal) -or
    $qualityWrapper.Contains(
        "quality-v0.8.ps1",
        [StringComparison]::Ordinal)) {
    throw 'Background-safe retained quality orchestration must use the canonical v0.9 gate.'
}

$quietGate = Get-Content -LiteralPath (
    Join-Path $root 'scripts\provider-desktop-quiet.ps1') -Raw
foreach ($marker in @(
    'GetCursorPos',
    'GetForegroundWindow',
    'GetLastInputInfo',
    'NOT_RUN_ENVIRONMENT_NOT_QUIET')) {
    if (-not $quietGate.Contains($marker, [StringComparison]::Ordinal)) {
        throw "Passive provider preflight gate is missing: $marker"
    }
}
if (-not $runtimePreflight.Contains(
        '[switch] $WaitForQuietDesktop',
        [StringComparison]::Ordinal) -or
    -not $runtimeWrapper.Contains(
        "'provider-runtime-preflight.ps1') -WaitForQuietDesktop",
        [StringComparison]::Ordinal)) {
    throw 'Canonical provider runtime must acquire a quiet desktop before dispatch.'
}
$quietIndex = $runtimePreflight.IndexOf(
    "'provider-desktop-quiet.ps1'", [StringComparison]::Ordinal)
$firstCaseIndex = $runtimePreflight.IndexOf(
    'foreach ($filter in $filters)', [StringComparison]::Ordinal)
if ($quietIndex -lt 0 -or $firstCaseIndex -lt 0 -or $quietIndex -gt $firstCaseIndex) {
    throw 'Quiet desktop acquisition must precede the first worker preflight case.'
}

Write-Host 'PASS background-safe native mutation, exact identity, foreground stop, authority faulting, and native regression source boundary'
