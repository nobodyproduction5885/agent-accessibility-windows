[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Read-Source([string] $Path) {
    Get-Content -LiteralPath (Join-Path $root $Path) -Raw
}
function Assert-Match([string] $Path, [string] $Pattern, [string] $Message) {
    if ((Read-Source $Path) -notmatch $Pattern) { throw $Message }
}
function Assert-NoMatch([string] $Path, [string] $Pattern, [string] $Message) {
    if ((Read-Source $Path) -match $Pattern) { throw $Message }
}

$required = @(
    'src\AgentAccess.External.Protocol\ExternalFrameCodec.cs',
    'src\AgentAccess.External.Client\ExternalGatewayClient.cs',
    'src\AgentAccess.External.Server\ExternalNamedPipeFactory.cs',
    'src\AgentAccess.External.Server\ExternalWindowsIdentityResolver.cs',
    'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs',
    'src\AgentAccess.External.Server\ExternalGatewaySessionGuards.cs',
    'src\AgentAccess.External.Server\ExternalGatewayRouteMapper.cs',
    'src\AgentAccess.Mcp\Program.cs',
    'src\AgentAccess.Mcp\AgentAccessTools.cs',
    'src\AgentAccess.Authorization\AgentAccessAuthorizationService.Bindings.cs')
foreach ($path in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $path) -PathType Leaf)) {
        throw "Required v0.5 security source is missing: $path"
    }
}

$protocolFiles = Get-ChildItem (Join-Path $root 'src\AgentAccess.External.Protocol') -Filter '*.cs' -File -Recurse
if ($protocolFiles | Select-String -Pattern 'System\.Windows\.Automation|AutomationElement|user32\.dll|kernel32\.dll|HttpClient|ModelContextProtocol|AgentAccess\.Provider') {
    throw 'External protocol must remain platform-neutral and separate from UIA, HTTP, MCP, and provider contracts.'
}

Assert-Match 'src\AgentAccess.External.Server\ExternalNamedPipeFactory.cs' 'SetAccessRuleProtection\([\s\S]*true[\s\S]*false' 'External pipe ACL must disable inheritance.'
Assert-Match 'src\AgentAccess.External.Server\ExternalNamedPipeFactory.cs' 'WindowsIdentity\.GetCurrent' 'External pipe ACL must derive the current user SID.'
Assert-Match 'src\AgentAccess.External.Server\ExternalNamedPipeFactory.cs' 'PipeRejectRemoteClients' 'External pipe must explicitly reject remote clients at native creation.'
Assert-Match 'src\AgentAccess.External.Server\ExternalNamedPipeFactory.cs' 'GetSecurityDescriptorBinaryForm[\s\S]*CreateNamedPipe' 'External pipe must apply its protected explicit current-user DACL during atomic native creation.'
Assert-Match 'src\AgentAccess.External.Server\ExternalNamedPipeFactory.cs' 'InheritHandle\s*=\s*false' 'External pipe handles must be non-inheritable.'
Assert-Match 'src\AgentAccess.External.Server\ExternalWindowsIdentityResolver.cs' 'RunAsClient' 'Gateway must derive the connected Windows SID through pipe impersonation.'
Assert-Match 'src\AgentAccess.External.Server\ExternalWindowsIdentityResolver.cs' 'GetNamedPipeClientProcessId' 'Gateway must derive the client PID from the pipe handle.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs' 'TryAcquire[\s\S]*Authenticate[\s\S]*MatchWindowsIdentity' 'Gateway admission must apply pressure limiting, credential authentication, and identity binding.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs' 'AuthorizationRevision[\s\S]*EnsureAuthorizationRevision' 'Gateway sessions must bind to and revalidate one authorization revision.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs' 'EnsureIdentityContinuity' 'Gateway requests must revalidate observed process identity.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs' 'clientEntered[\s\S]*ExitClient' 'Per-client counters must release only admitted client slots.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs' 'EXTERNAL_REQUEST_DUPLICATE' 'Gateway must reject duplicate request IDs.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayHostedService.cs' 'envelope\.RequestId[\s\S]*envelope\.Operation[\s\S]*session\.SessionId' 'Request failures must preserve exact correlation.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewaySessionGuards.cs' 'CryptographicOperations\.FixedTimeEquals' 'Session executable identity hashes must use constant-time comparison.'
Assert-Match 'src\AgentAccess.Authorization\AgentAccessAuthorizationService.Bindings.cs' 'CryptographicOperations\.FixedTimeEquals' 'Authorization executable identity hashes must use constant-time comparison.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayRouteMapper.cs' 'EXTERNAL_ACTIONS_DISABLED' 'External action disablement must be enforced independently.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayRouteMapper.cs' 'ReadAsStreamAsync[\s\S]*MaximumResponseBytes' 'Upstream responses must be bounded while streaming, before allocation.'
Assert-Match 'src\AgentAccess.External.Server\ExternalGatewayRouteMapper.cs' 'ExternalOperation\.ActionExecute[\s\S]*Idempotency-Key' 'Mutating gateway requests must forward idempotency explicitly.'
Assert-NoMatch 'src\AgentAccess.External.Server\ExternalGatewayRouteMapper.cs' 'new\s+Uri\s*\(\s*(payload|reader)' 'Gateway routes must not construct arbitrary URIs from client payload.'
Assert-Match 'src\AgentAccess.External.Client\ExternalGatewayClient.cs' 'AbortConnectionUnsafe' 'Client transport failures must invalidate the connection before retry.'
Assert-NoMatch 'src\AgentAccess.Admin\Program.cs' '"--sid"' 'Admin binding creation must not accept a caller-supplied SID option.'
Assert-Match 'src\AgentAccess.Admin\Program.cs' 'WindowsIdentity\.GetCurrent' 'Admin binding creation must capture the current Windows SID.'

$mcpFiles = Get-ChildItem (Join-Path $root 'src\AgentAccess.Mcp') -Filter '*.cs' -File -Recurse
if ($mcpFiles | Select-String -Pattern 'AutomationElement|System\.Windows\.Automation|AgentAccess\.Windows|AgentAccess\.Provider|AgentAccess\.SecureApi|AgentAccess\.Api|HttpClient|NamedPipeServerStream|Process\.Start\(|Registry(Key)?\b') {
    throw 'Thin MCP adapter contains a forbidden direct provider, Secure API, process, registry, or server dependency.'
}
if ($mcpFiles | Select-String -Pattern 'Console\.Write(Line)?\(') {
    throw 'MCP adapter must reserve stdout for protocol traffic.'
}
Assert-Match 'src\AgentAccess.Mcp\Program.cs' 'WithStdioServerTransport' 'MCP must use stdio transport.'
Assert-Match 'src\AgentAccess.Mcp\Program.cs' 'LogToStandardErrorThreshold' 'MCP logs must use stderr.'
Assert-Match 'src\AgentAccess.Mcp\AgentAccessMcpOptions.cs' 'AGENTACCESS_MCP_ENABLE_ACTIONS[\s\S]*"1"[\s\S]*StringComparison\.Ordinal' 'MCP actions must be disabled by default and enabled only by the exact value 1.'
Assert-Match 'src\AgentAccess.Mcp\AgentAccessMcpGateway.cs' 'ActionsAvailable' 'MCP mutation must also honor the gateway-negotiated action switch.'
Assert-Match 'src\AgentAccess.Mcp\AgentAccessTools.cs' 'AgentAccess MCP actions are disabled locally' 'MCP action execution must fail closed when locally disabled.'
Assert-NoMatch 'src\AgentAccess.Mcp\AgentAccess.Mcp.csproj' 'AgentAccess\.(Windows|Provider|SecureApi|Api)' 'MCP project references a forbidden host/provider assembly.'

Assert-NoMatch 'src\AgentAccess.External.Server\AgentAccess.External.Server.csproj' 'PackageReference Include="System\.IO\.Pipes\.AccessControl"' 'External server must use the .NET 10 inbox pipe ACL APIs without a redundant package reference.'
Assert-Match 'src\AgentAccess.Mcp\AgentAccess.Mcp.csproj' 'ModelContextProtocol" Version="2\.2\.0"' 'MCP must pin the official stable SDK version.'
Assert-NoMatch 'src\AgentAccess.External.Server\ExternalGatewayRouteMapper.cs' 'ExternalOperation\.(None|ServiceInfo).*https?://' 'Gateway route table must remain relative and local.'
Assert-Match 'src\AgentAccess.External.Protocol\ExternalJson.cs' 'allowIntegerValues:\s*false' 'External JSON enums must reject numeric values.'
Assert-Match 'src\AgentAccess.External.Protocol\ExternalJson.cs' 'UnmappedMemberHandling\s*=\s*JsonUnmappedMemberHandling\.Disallow' 'External JSON must reject unknown members.'

# Runtime acceptance must remove its exact temporary evidence root even when
# Windows releases an owned process/file handle shortly after process exit.
# The bounded retry may not hide permanent residue or disclose local paths.
$runtimeAcceptance = 'src\AgentAccess.External.Server.SelfTest\ExternalRuntimeAcceptance.cs'
Assert-Match $runtimeAcceptance 'DeleteTemporaryEvidenceAsync\(temporaryRoot\)' 'External runtime acceptance lost owned evidence cleanup.'
Assert-Match $runtimeAcceptance 'maximumAttempts\s*=\s*12' 'External runtime evidence deletion retry must stay bounded.'
Assert-Match $runtimeAcceptance 'catch \(IOException\) when \(attempt < maximumAttempts\)' 'External runtime cleanup must handle bounded transient IO errors.'
Assert-Match $runtimeAcceptance 'catch \(UnauthorizedAccessException\) when \(attempt < maximumAttempts\)' 'External runtime cleanup must handle bounded transient access errors.'
Assert-Match $runtimeAcceptance 'Directory\.Exists\(temporaryRoot\)' 'External runtime cleanup must verify the exact temporary root is removed.'
Assert-Match $runtimeAcceptance 'failures\.Add\("ACCEPTANCE_TEMP_CLEANUP_FAILED"\)' 'External runtime cleanup failures must remain terminal.'
Assert-Match $runtimeAcceptance 'cleanupError\.HResult' 'External runtime cleanup failures must expose safe error classification.'
Assert-NoMatch $runtimeAcceptance 'cleanupError\.(Message|ToString)' 'External runtime cleanup must not leak local evidence paths or content.'
Assert-Match $runtimeAcceptance 'BoundedActionStatus\(response\.Body\)' 'External action 422 must reveal sanitized structured failure fields.'
Assert-Match $runtimeAcceptance 'resultCode=' 'External action diagnostics must include the provider result code.'
Assert-Match $runtimeAcceptance 'verificationCode=' 'External action diagnostics must include the verification failure code.'
Assert-Match $runtimeAcceptance 'postconditionCode=' 'External action diagnostics must include the postcondition failure code.'
Assert-Match $runtimeAcceptance 'code\.All\(' 'External action diagnostics must use a fixed safe-code alphabet.'

# The first external native action must run after passive quiet acquisition.
# The optional action-scoped test witness only classifies failure; it never
# restores focus, injects input or turns an unsuccessful response into a PASS.
Assert-Match 'scripts\external-runtime-acceptance.ps1' "'provider-desktop-quiet.ps1'" 'External runtime acceptance lost bounded pre-run desktop stabilization.'
Assert-Match $runtimeAcceptance 'using \(var desktop = new ActionWorkerSafetyMonitor\(\)\)' 'External action diagnostic lost its passive desktop witness.'
Assert-Match $runtimeAcceptance 'catch \(ForegroundSafetyException\)' 'External action diagnostic lost foreground classification.'
Assert-Match $runtimeAcceptance 'catch \(ActionWorkerPointerException\)' 'External action diagnostic lost pointer classification.'
Assert-Match $runtimeAcceptance 'DIAG external first action: desktop=' 'External action failure diagnostic is missing.'
Assert-NoMatch $runtimeAcceptance 'desktopStatus\s*=\s*[^;\r\n]*\.Message' 'External action diagnostic must not forward provider or desktop exception text.'

# Executables in an owned acceptance evidence tree must not retain the
# disposable root as their Windows process working directory. The fixed
# repository-scoped git command keeps its original checkout CWD.
Assert-Match $runtimeAcceptance 'requestedWorkingDirectory\.StartsWith\(' 'External test harness lost disposable-directory containment detection.'
Assert-Match $runtimeAcceptance 'temporaryParent \+ Path\.DirectorySeparatorChar' 'External test harness lost exact temp-tree boundary matching.'
Assert-Match $runtimeAcceptance 'disposableWorkingDirectory\s*\?\s*temporaryParent\s*:\s*requestedWorkingDirectory' 'External test harness must launch temporary children outside evidence roots.'
Assert-Match $runtimeAcceptance 'WorkingDirectory = launchWorkingDirectory' 'External test harness must pass its stable CWD to launched processes.'
Assert-Match $runtimeAcceptance 'Path\.GetFullPath\(workingDirectory\)' 'External test harness must normalize the caller-owned working directory.'

Write-Host 'PASS v0.5 external identity, revision, fixed-route, and thin MCP security invariants'
