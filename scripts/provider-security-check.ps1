[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Assert-Text {
    param([string] $Path, [string] $Pattern, [string] $Message)
    $content = Get-Content -LiteralPath (Join-Path $root $Path) -Raw
    if ($content -notmatch $Pattern) { throw $Message }
}

function Assert-NoText {
    param([string] $Path, [string] $Pattern, [string] $Message)
    $content = Get-Content -LiteralPath (Join-Path $root $Path) -Raw
    if ($content -match $Pattern) { throw $Message }
}

$required = @(
    'src\AgentAccess.Provider.Protocol\ProviderFrameCodec.cs',
    'src\AgentAccess.Provider.Client\ProviderClient.cs',
    'src\AgentAccess.Provider.Supervisor\ProviderSupervisor.cs',
    'src\AgentAccess.Provider.Worker\ProviderWorkerHost.cs',
    'src\AgentAccess.Provider.FaultTarget\Program.cs',
    'src\AgentAccess.DeveloperView\AgentViewDiagnosticExporter.cs',
    'src\AgentAccess.Overlay\HighlightWindow.xaml.cs',
    'src\AgentAccess.Observation\UiObservationSession.cs',
    'src\AgentAccess.Api\ProviderRuntimeFacade.cs',
    'src\AgentAccess.Cli\ObservationCommand.cs',
    'schemas\provider-capture-request.schema.json',
    'schemas\ui-observation-event.schema.json',
    'examples\provider-capture-request.json',
    'scripts\secure-provider-matrix.ps1',
    'src\AgentAccess.Authorization\AgentAccessAuthorizationService.Scope.cs',
    'Directory.Build.targets')
foreach ($path in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $path) -PathType Leaf)) {
        throw "Required v0.4 source is missing: $path"
    }
}

Assert-Text 'src\AgentAccess.Provider.Protocol\ProviderFrameCodec.cs' `
    'FrameMagic' 'Provider frame magic validation is missing.'
Assert-Text 'src\AgentAccess.Provider.Protocol\ProviderFrameCodec.cs' `
    'PROVIDER_FRAME_TRUNCATED' 'Truncated provider frame handling is missing.'
Assert-Text 'src\AgentAccess.Provider.Protocol\ProviderJson.cs' `
    'UnmappedMemberHandling\.Disallow' 'Provider JSON must reject unknown members.'
Assert-Text 'src\AgentAccess.Provider.Protocol\ProviderJson.cs' `
    'allowIntegerValues:\s*false' 'Provider JSON must reject numeric enums.'
Assert-Text 'schemas\provider-capture-request.schema.json' `
    '"required"\s*:\s*\[[\s\S]*"nativeWindowHandle"[\s\S]*"publishActionRegistry"[\s\S]*"maxDepth"[\s\S]*"maxElements"[\s\S]*"maxValueLength"' `
    'Private provider capture schema must require every bounded capture field.'
Assert-Text 'schemas\provider-capture-request.schema.json' `
    '"captureObservationWindow"[\s\S]*"publishActionRegistry"\s*:\s*\{\s*"const"\s*:\s*false' `
    'Private provider capture schema must keep observation capture read-only.'
$captureExample = Get-Content -LiteralPath `
    (Join-Path $root 'examples\provider-capture-request.json') -Raw
if (-not ($captureExample | Test-Json -SchemaFile `
        (Join-Path $root 'schemas\provider-capture-request.schema.json'))) {
    throw 'Private provider capture example does not match its JSON Schema.'
}
Assert-Text 'src\AgentAccess.Provider.Client\ProviderClient.cs' `
    'validated handshake establishes the initial liveness baseline' `
    'Provider heartbeat age must start from the validated handshake.'
Assert-Text 'src\AgentAccess.Provider.Client\ProviderClient.cs' `
    'case ProviderMessageKind\.Heartbeat:[\s\S]*Volatile\.Write\(\s*ref _lastHeartbeatUtcTicks,\s*DateTimeOffset\.UtcNow\.UtcTicks\)' `
    'Only unsolicited heartbeat handling may refresh provider heartbeat age.'
Assert-Text 'src\AgentAccess.Provider.Supervisor\ProviderSupervisor.cs' `
    'PipeOptions\.CurrentUserOnly' 'Private provider pipe must be current-user-only.'
Assert-Text 'src\AgentAccess.Provider.Supervisor\ProviderSupervisor.cs' `
    'Kill\(entireProcessTree:\s*true\)' 'Supervisor must physically terminate failed workers.'
Assert-Text 'src\AgentAccess.Provider.Supervisor\ProviderSupervisor.cs' `
    'PROVIDER_GENERATION_LOST' 'Worker generation loss must invalidate dependent state.'
Assert-Text 'src\AgentAccess.Provider.Worker\ProviderWorkerHost.Requests.cs' `
    'try\s*\{[\s\S]{0,240}ReadPayload<ProviderExecuteActionRequest>[\s\S]{0,900}PROVIDER_REGISTRY_STALE[\s\S]{0,1200}finally\s*\{[\s\S]{0,180}_registry\.Invalidate\(\)' `
    'Worker registry validation and execution must share one unconditional invalidation scope.'
Assert-Text 'src\AgentAccess.Provider.Worker\ProviderWorkerHost.Requests.cs' `
    'ValidateCaptureMode\(\s*envelope\.Operation,\s*request\.PublishActionRegistry\)[\s\S]{0,240}ValidateCaptureRequest\(request, active, observation\)[\s\S]{0,480}Interlocked\.Exchange\(ref _registryToken, null\)' `
    'Worker capture mode must bind registry publication and invalidate the prior token before replacement.'
Assert-Text 'src\AgentAccess.Provider.Worker\Program.cs' `
    'catch\s*\{[\s\S]*Environment\.ExitCode' 'Worker stderr must not leak provider or UI details.'
Assert-Text 'src\AgentAccess.Overlay\HighlightWindow.xaml.cs' `
    'WsExTransparent' 'Highlight must be click-through.'
Assert-Text 'src\AgentAccess.Overlay\HighlightWindow.xaml.cs' `
    'WsExNoActivate' 'Highlight must not activate or steal focus.'
Assert-Text 'src\AgentAccess.DeveloperView\AgentViewDiagnosticExporter.cs' `
    'passwordValues' 'Diagnostic export must explicitly exclude password values.'
Assert-Text 'src\AgentAccess.DeveloperView\AgentViewDiagnosticExporter.cs' `
    'rawUiaObjects' 'Diagnostic export must explicitly exclude raw UIA objects.'
Assert-Text 'src\AgentAccess.Observation\UiObservationSession.cs' `
    'UiObservationEventKind\.ProviderGenerationLost' `
    'Observation runtime must retain first-class provider-generation loss.'
Assert-Text 'src\AgentAccess.Observation\UiObservationSession.cs' `
    'PROVIDER_GENERATION_LOST' `
    'Observation runtime must publish the stable provider-generation terminal code.'
Assert-NoText 'src\AgentAccess.Api\ProviderRuntimeFacade.cs' `
    'GenerationTerminating|ProviderGenerationLost' `
    'Compatibility and Secure API wiring must not translate provider-generation loss.'
Assert-NoText 'src\AgentAccess.Cli\ObservationCommand.cs' `
    'GenerationTerminating|ProviderGenerationLost[\s\S]{0,240}WindowClosed' `
    'CLI wiring must not translate provider-generation loss to window close.'
Assert-Text 'src\AgentAccess.Api\ProviderRuntimeFacade.cs' `
    'public IUiObservationSignalSource Create\(\)[\s\S]*_provider\.Create\(\)' `
    'Compatibility and Secure API wiring must preserve provider signals directly.'
Assert-Text 'src\AgentAccess.Cli\ObservationCommand.cs' `
    'new UiObservationSessionManager\([\s\S]*provider,\s*provider,\s*new PermissiveProviderProbe' `
    'CLI observation must preserve direct provider signals and exact-handle startup.'
Assert-Text 'src\AgentAccess.Cli\ObservationCommand.cs' `
    'if \(options\.Handle is long handle\)[\s\S]*return handle;' `
    'CLI exact-handle observation must not require a prior window-list request.'
$observationSchema = Get-Content -LiteralPath `
    (Join-Path $root 'schemas\ui-observation-event.schema.json') -Raw
if ([regex]::Matches($observationSchema, '"providerGenerationLost"').Count -ne 2) {
    throw 'Observation event schema must expose provider-generation event and signal kinds.'
}
Assert-Text 'scripts\secure-provider-matrix.ps1' `
    "Key\s*=\s*'MicrosoftEdge'[\s\S]{0,160}ProcessNames\s*=\s*@\('msedge'\)" `
    'The v0.4 provider matrix must require Microsoft Edge explicitly.'
Assert-NoText 'scripts\secure-provider-matrix.ps1' `
    "BrowserChrome|Google/Chrome|ProcessNames\s*=\s*@\('msedge',\s*'chrome'\)" `
    'The v0.4 Edge row must not permit Chrome substitution.'
Assert-Text 'scripts\secure-provider-matrix.ps1' `
    '/v1/provider/health' `
    'The provider matrix must collect isolated-provider health evidence.'
Assert-Text 'scripts\secure-provider-matrix.ps1' `
    'activeObservationsWhileOpen[\s\S]{0,700}restartBudgetRemaining[\s\S]{0,400}packageIdentityVerified' `
    'The provider matrix must emit bounded privacy-safe provider health evidence.'
Assert-Text 'scripts\secure-provider-matrix.ps1' `
    '\$id = \[int\]\$Resolution\.Window\.processId[\s\S]{0,500}ApplicationFrameHost[\s\S]{0,800}\$script:ownedProcessIds\[\$id\] = @\(\$processName\)' `
    'Provider-matrix cleanup must track only the exact selected process and preserve shared Windows hosts.'
Assert-Text 'scripts\secure-provider-matrix.ps1' `
    'function Add-ExactReadGrant[\s\S]{0,1200}processNames\s*=\s*@\(\[string\]\$Window\.processName\)[\s\S]{0,300}nativeWindowHandles\s*=\s*@\(\[long\]\$Window\.nativeWindowHandle\)' `
    'Provider-matrix grants must bind the exact resolved window process identity and native handle.'
Assert-NoText 'scripts\secure-provider-matrix.ps1' `
    'function Add-ExactReadGrant[\s\S]{0,900}windowTitlePatterns' `
    'Provider-matrix grants must not bind mutable window titles.'
Assert-Text 'scripts\secure-provider-matrix.ps1' `
    "scopeDimensions\s*=\s*@\('process',\s*'handle'\)" `
    'Provider-matrix evidence must report only the enforced stable scope dimensions.'
Assert-Text 'scripts\secure-provider-matrix.ps1' `
    'function Assert-ScopedWindowDisclosure[\s\S]{0,1800}nativeWindowHandle[\s\S]{0,400}processId[\s\S]{0,300}processName' `
    'Provider-matrix disclosure must prove the exact selected process and handle before capture.'
Assert-Text 'src\AgentAccess.Authorization\AgentAccessAuthorizationService.Scope.cs' `
    'ScopeMatches\([\s\S]{0,300}MatchStrings\(scope\.ProcessNames,[\s\S]{0,180}&& MatchStrings\(scope\.WindowTitlePatterns,[\s\S]{0,180}&& MatchHandles\(scope\.NativeWindowHandles' `
    'Authorization scope dimensions must remain conjunctive.'
Assert-Text 'Directory.Build.targets' `
    'already-built private worker dependency closure' `
    'Host packaging must copy an already-built worker dependency closure.'

$buildTargets = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.targets') -Raw
if ($buildTargets -match '<MSBuild\b') {
    throw 'Host packaging must not start a nested or concurrent provider-worker build.'
}

$protocolFiles = Get-ChildItem `
    -LiteralPath (Join-Path $root 'src\AgentAccess.Provider.Protocol') `
    -Filter '*.cs' -File -Recurse
if ($protocolFiles | Select-String -Pattern 'System\.Windows\.Automation|AutomationElement|user32\.dll') {
    throw 'Provider protocol must remain platform-neutral and free of UIA/Win32 objects.'
}

$developerFiles = Get-ChildItem `
    -LiteralPath (Join-Path $root 'src\AgentAccess.DeveloperView') `
    -Filter '*.cs' -File -Recurse
if ($developerFiles | Select-String -Pattern 'AutomationElement|System\.Windows\.Automation') {
    throw 'Developer View contracts must not expose raw UIA objects.'
}

# Product process launch is permitted only in the provider supervisor, its fixed
# one-action child launcher, the two
# fixed installation authorities, and the fixed v0.9 matrix target authority.
# Deterministic self-test executables may launch their own local fixtures.
Assert-Text 'src\AgentAccess.Installation.Windows\WindowsRoleLauncher.cs' `
    'AllowedRoles[\s\S]{0,1600}PackageVerifier[\s\S]{0,5000}UseShellExecute\s*=\s*false' `
    'The installed role launcher must retain its fixed role allowlist, verified active package, and non-shell launch.'
Assert-Text 'src\AgentAccess.Bootstrap\Program.cs' `
    'args\.Length\s*!=\s*2[\s\S]{0,2600}WindowsReleaseTrustProvider\.CreatePackageServices[\s\S]{0,1600}verification\.Verifier\.VerifyAsync[\s\S]{0,2600}UseShellExecute\s*=\s*false' `
    'Bootstrap must retain exact arguments, composed release-trust verification, active-package resolution, and non-shell launch.'
Assert-Text 'src\AgentAccess.Evaluation.Matrix.Windows\FixedMatrixTargetActivator.cs' `
    'public async Task<MatrixActivationOutcome> ActivateAsync\(\s*MatrixApplicationTarget target[\s\S]{0,800}FixedActivationSpec\.Create\(target\)[\s\S]{0,30000}Process\.Start\(info\)' `
    'The matrix launcher must retain its fixed-enum public input and private fixed activation specification.'
Assert-Text 'src\AgentAccess.Provider.Worker\ActionWorkerClient.cs' `
    'ActionWorkerPackageLease\(_packageDirectory\)[\s\S]{0,2200}Process.Start\(start\)[\s\S]{0,600}KillOnCloseProcessJob.Assign\(child\)[\s\S]{0,600}package.VerifyLaunched\(child, childStart\)' `
    'The action child launcher must retain its fixed verified package, owned job and launched-image verification.'
$productFiles = Get-ChildItem `
    -LiteralPath (Join-Path $root 'src') `
    -Filter '*.cs' -File -Recurse | Where-Object {
        $_.FullName -notmatch 'SelfTest[\\/]' -and
        $_.FullName -notmatch 'Provider\.FaultTarget[\\/]'
    }
$processStarts = $productFiles | Select-String -Pattern 'Process\.Start\('
$permittedLaunchAuthorities = @(
    'src\AgentAccess.Provider.Supervisor\ProviderSupervisor.cs',
    'src\AgentAccess.Provider.Worker\ActionWorkerClient.cs',
    'src\AgentAccess.Installation.Windows\WindowsRoleLauncher.cs',
    'src\AgentAccess.Bootstrap\Program.cs',
    'src\AgentAccess.Evaluation.Matrix.Windows\FixedMatrixTargetActivator.cs')
$unexpected = @($processStarts | Where-Object {
    $relative = [System.IO.Path]::GetRelativePath($root, $_.Path)
    $relative -notin $permittedLaunchAuthorities
})
if ($unexpected.Count -ne 0) {
    throw "Product process launch exists outside the provider supervisor: $($unexpected.Path -join ', ')"
}

if (Test-Path -LiteralPath (Join-Path $root 'tools\v03-overlay')) {
    throw 'Temporary v0.3 transport material must not reappear.'
}

Write-Host 'PASS provider isolation and Developer View security invariants'
