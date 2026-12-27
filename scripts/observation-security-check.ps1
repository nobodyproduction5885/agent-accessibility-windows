[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$apiHost = Get-Content (Join-Path $root 'src/AgentAccess.Api/Program.cs') -Raw
$endpoints = Get-Content (Join-Path $root 'src/AgentAccess.Api/ProviderObservationEndpoints.cs') -Raw
$signals = Get-Content (Join-Path $root 'src/AgentAccess.Windows/UiaObservationSignalSource.cs') -Raw
$session = Get-Content (Join-Path $root 'src/AgentAccess.Observation/UiObservationSession.cs') -Raw
$manager = Get-Content (Join-Path $root 'src/AgentAccess.Observation/UiObservationSessionManager.cs') -Raw
$snapshot = Get-Content (Join-Path $root 'src/AgentAccess.Windows/UiaSnapshotSource.cs') -Raw
$eventContract = Get-Content (Join-Path $root 'src/AgentAccess.Core/ObservationModels.cs') -Raw
$api = $apiHost + [Environment]::NewLine + $endpoints

foreach ($required in @(
    'IPAddress.IsLoopback',
    'MaxRequestBodySize = 64 * 1024',
    'UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow',
    'allowIntegerValues: false',
    'INVALID_EVENT_CURSOR',
    'TryReadResumeCursor',
    'text/event-stream',
    'cursor-gap',
    'CacheControl = "no-store"')) {
    if ($api -notmatch [Regex]::Escape($required)) {
        throw "AgentAccess.Api observation surface is missing required guard '$required'."
    }
}

foreach ($prohibited in @(
    'Process.Start',
    'System.Diagnostics.Process',
    'SendInput',
    'mouse_event',
    'keybd_event',
    'AutomationElement.FromPoint')) {
    if ($api -match [Regex]::Escape($prohibited)) {
        throw "AgentAccess.Api observation surface contains prohibited capability '$prohibited'."
    }
}

foreach ($required in @(
    'TreeScope.Subtree',
    'UiObservationSignalKind.PropertyChanged',
    'UiObservationSignalKind.StructureChanged',
    'UiObservationSignalKind.WindowClosed',
    'ObserveCallbackAsync',
    'TryRegister',
    'RemoveAutomationPropertyChangedEventHandler',
    'RemoveStructureChangedEventHandler',
    'RemoveAutomationEventHandler')) {
    if ($signals -notmatch [Regex]::Escape($required)) {
        throw "UIA observation signal source is missing '$required'."
    }
}

if ($signals -match 'RemoveAllEventHandlers') {
    throw 'UIA observation cleanup must remove exact handlers, never all provider handlers.'
}

if ($signals -match 'args\.NewValue' -or $signals -match 'AutomationElement\s+sender') {
    throw 'UIA callbacks must not emit raw property values or strongly retain sender elements.'
}

foreach ($required in @(
    'BoundedChannelFullMode.Wait',
    'RecordDroppedSignal',
    'SIGNAL_BUFFER_FULL',
    'Task.WhenAny',
    'ObserveLateCaptureAsync',
    'CAPTURE_TIMEOUT',
    'CAPTURE_FAILURE_LIMIT',
    'SNAPSHOT_WINDOW_MISMATCH',
    'Monitor.TryEnter',
    'EnqueueProviderSignal',
    'SignalSourceCleanup')) {
    if ($session -notmatch [Regex]::Escape($required)) {
        throw "Observation session is missing required bounded behavior '$required'."
    }
}

if ($snapshot -notmatch 'CaptureObservationWindowAsync' -or $snapshot -notmatch 'publishRegistry: false') {
    throw 'Observation capture must use a dedicated read-only path that does not publish the action registry.'
}

foreach ($required in @(
    'IsHandleReserved',
    'SignalSourceCleanup.IsCompleted',
    'SignalSourceCleanupSucceeded',
    'SafeMaximumSessions')) {
    if ($manager -notmatch [Regex]::Escape($required)) {
        throw "Observation manager is missing bounded cleanup-reservation guard '$required'."
    }
}

foreach ($prohibited in @('UiElement', 'AutomationElement', 'Value')) {
    if ($eventContract -match "record UiObservationEvent[\s\S]{0,1200}\b$prohibited\b") {
        throw "Observation event contract may expose prohibited UI content type '$prohibited'."
    }
}

Write-Host 'PASS observation security invariants'
