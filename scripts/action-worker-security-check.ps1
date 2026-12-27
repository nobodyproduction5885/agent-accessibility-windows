# NW-ScriptId: agentaccess.action-worker-security-check
# NW-Revision: 1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$required = [ordered]@{
    'src/AgentAccess.Provider.Protocol/ActionWorkerProtocol.cs' = @(
        'action-worker/1.0', '128 * 1024', 'TokenEquals', 'Digest(request)',
        'RegistryConsumed', 'UiActionResultSafety.Redact')
    'src/AgentAccess.Provider.Worker/ActionWorkerClient.cs' = @(
        'KillOnCloseProcessJob.Assign(child)', 'package.VerifyLaunched(child, childStart)',
        'ActionWorkerProcessIdentity.VerifyPeer', 'start.Environment.Clear()',
        'onWriteStarting: () => mayHaveExecuted = true', 'ACTION_OUTCOME_UNKNOWN',
        'FOREGROUND_CHANGED', 'pipe.Dispose()', 'job?.Dispose()',
        'child.Kill(entireProcessTree: true)', 'ActionWorkerProtocol.ShutdownTimeout')
    'src/AgentAccess.Action.Worker/ActionWorkerHost.cs' = @(
        'WatchParentAsync', 'Environment.Exit(2)', 'Environment.Exit(3)',
        'new UiaOperationExecutor()', 'new BackgroundSafeUiaActionClient()',
        'ActionWorkerProtocol.Validate(request)', 'ActionWorkerProtocol.ValidateEnvelope',
        'ActionWorkerProcessIdentity.VerifyPeer', 'ActionWorkerSafetyMonitor')
    'src/AgentAccess.Windows/ActionWorkerProcessIdentity.cs' = @(
        'FileShare.Read', 'FileAttributes.ReparsePoint', 'SHA256.HashData',
        'QueryFullProcessImageName', 'GetNamedPipeClientProcessId', 'GetNamedPipeServerProcessId')
    'src/AgentAccess.Windows/ActionWorkerPipeFactory.cs' = @(
        'SetAccessRuleProtection(isProtected: true, preserveInheritance: false)',
        'InheritHandle = false', '0x00080000', '0x00000008, 1', 'sid, PipeAccessRights.FullControl')
    'src/AgentAccess.Windows/ActionWorkerSafetyMonitor.cs' = @(
        'ForegroundMutationMonitor', 'Interlocked.Exchange(ref _pointerChanged, 1)', 'Thread.Sleep(1)')
    'src/AgentAccess.Provider.RuntimeSelfTest/ActionWorkerSecurityTests.cs' = @(
        'bad-nonce', 'bad-correlation', 'bad-generation', 'oversized', 'corrupt',
        'duplicate', 'crash', 'lost-reply', 'hang', 'cancel', 'job-close', 'ParentDeathAsync')
}
foreach ($entry in $required.GetEnumerator()) {
    $source = Get-Content -LiteralPath (Join-Path $root $entry.Key) -Raw
    foreach ($marker in $entry.Value) {
        if (-not $source.Contains($marker, [StringComparison]::Ordinal)) {
            throw "Action-worker security boundary is missing: $($entry.Key) / $marker"
        }
    }
}
$hostSource = Get-Content -LiteralPath (Join-Path $root 'src/AgentAccess.Provider.Worker/ProviderWorkerHost.Requests.cs') -Raw
if ($hostSource -notmatch 'PrepareNativeAsync[\s\S]{0,700}Interlocked.Exchange\(ref _registryToken, null\)[\s\S]{0,100}_registry.Invalidate\(\)[\s\S]{0,140}_actionWorker.ExecuteAsync') {
    throw 'Exact immutable binding must be prepared and registry authority consumed before worker launch.'
}
$broker = Get-Content -LiteralPath (Join-Path $root 'src/AgentAccess.Windows/UiaActionBroker.cs') -Raw
if ($broker.Contains('BackgroundSafeUiaActionClient', [StringComparison]::Ordinal)) {
    throw 'A same-process mutation route remains in the provider broker.'
}
foreach ($file in @(
    'src/AgentAccess.Action.Worker/ActionWorkerHost.cs',
    'src/AgentAccess.Action.Worker/Program.cs',
    'src/AgentAccess.Provider.Worker/ActionWorkerClient.cs')) {
    $source = Get-Content -LiteralPath (Join-Path $root $file) -Raw
    if ($source -match 'System.Windows.Automation|AutomationElement.FromHandle|SendInput|SetForegroundWindow|SetCursorPos|mouse_event|keybd_event|action-worker-fault|Console.Write|Console.Error|AGENTACCESS_CLIENT_SECRET') {
        throw "Managed observation, injection, fault selectors or raw output crossed the production action-worker boundary: $file"
    }
}
$binding = Get-Content -LiteralPath (Join-Path $root 'src/AgentAccess.Core/UiNativeActionBinding.cs') -Raw
if ($binding -match 'System.Windows|Interop.UIAutomationClient|IntPtr|IUIAutomationElement' -or
    -not $binding.Contains('Array.AsReadOnly', [StringComparison]::Ordinal)) {
    throw 'The immutable action binding must remain platform-neutral data without COM objects.'
}
$example = Get-Content -LiteralPath (Join-Path $root 'examples/action-worker-request.json') -Raw
if (-not ($example | Test-Json -SchemaFile (Join-Path $root 'schemas/action-worker.schema.json'))) {
    throw 'Action-worker example does not satisfy its strict schema.'
}
Write-Host 'PASS one-action authority, native isolation, private framing, package/pipe/job security and privacy source boundaries'
