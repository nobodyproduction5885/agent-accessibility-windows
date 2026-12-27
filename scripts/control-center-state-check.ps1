[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Read-Source([string] $RelativePath) {
    $path = Join-Path $root $RelativePath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required Control Center source is missing: $RelativePath"
    }
    Get-Content -LiteralPath $path -Raw
}

$coordinator = Read-Source `
    'src\AgentAccess.ControlCenter\ControlCenterCoordinator.cs'
$window = Read-Source `
    'src\AgentAccess.ControlCenter\MainWindow.xaml.cs'
$documentation = Read-Source 'docs\CONTROL_CENTER.md'

foreach ($required in @(
    'GetInstalledClient',
    'CONTROL_CENTER_CLIENT_STATE_INVALID',
    'CONTROL_CENTER_CLIENT_ALREADY_ENROLLED',
    'CONTROL_CENTER_CLIENT_NOT_ENROLLED')) {
    if (-not $coordinator.Contains($required, [StringComparison]::Ordinal)) {
        throw "Control Center is missing the installed-client state guard: $required"
    }
}

foreach ($required in @(
    'Loaded += OnLoaded',
    '_coordinator.GetInstalledClient()',
    'ApplyInstalledClient(descriptor)',
    'ApplyInstalledClient(descriptor: null)',
    'CreateMcpConfigurationAsync(descriptor.Target)')) {
    if (-not $window.Contains($required, [StringComparison]::Ordinal)) {
        throw "Control Center does not restore or clear the persisted client state: $required"
    }
}

if ($window.Contains(
        'Loaded += async (_, _) => await RunAsync(_coordinator.RefreshAsync)',
        [StringComparison]::Ordinal)) {
    throw 'Control Center still refreshes without restoring the persisted client.'
}

if (-not $documentation.Contains(
        'enroll one installed MCP client',
        [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The Control Center documentation no longer defines the singular installed-client boundary.'
}

Write-Host 'PASS Control Center restores exactly one persisted installed MCP client'
