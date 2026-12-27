[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$setupPath = Join-Path $root (
    'src\AgentAccess.Setup\bin\Release\net10.0-windows\AgentAccess.Setup.exe')
if (-not (Test-Path -LiteralPath $setupPath -PathType Leaf)) {
    throw 'The Release Setup executable is unavailable for runtime contract validation.'
}

$caseRoot = Join-Path ([IO.Path]::GetTempPath()) (
    'agentaccess-setup-contract-' + [guid]::NewGuid().ToString('N'))
$productRoot = Join-Path $caseRoot 'product'
$stateRoot = Join-Path $caseRoot 'state'
[void](New-Item -ItemType Directory -Path $caseRoot)

try {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $setupPath
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    [void]$start.ArgumentList.Add('purge-user-data')
    [void]$start.ArgumentList.Add('--credential-target')
    [void]$start.ArgumentList.Add('invalid/target')
    $start.Environment['AGENTACCESS_INSTALL_PRODUCT_ROOT'] = $productRoot
    $start.Environment['AGENTACCESS_INSTALL_STATE_ROOT'] = $stateRoot

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    if (-not $process.Start()) {
        throw 'The Setup runtime contract process did not start.'
    }
    try {
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill($true)
            throw 'The Setup runtime contract process timed out.'
        }
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 2) {
            throw "Invalid Setup credential target returned exit code $($process.ExitCode), expected 2."
        }
        if ($stderr.Trim() -cne 'INSTALLATION_ARGUMENTS_INVALID') {
            throw 'Invalid Setup credential target did not emit the fixed argument error.'
        }
        if (-not [string]::IsNullOrWhiteSpace($stdout)) {
            throw 'Invalid Setup credential target unexpectedly emitted standard output.'
        }
        if (Test-Path -LiteralPath $productRoot) {
            throw 'Invalid Setup credential target mutated the product root.'
        }
        if (Test-Path -LiteralPath $stateRoot) {
            throw 'Invalid Setup credential target mutated the state root.'
        }
    }
    finally {
        $process.Dispose()
    }

    Write-Host 'PASS Setup invalid credential target runtime contract: exit 2, fixed error, no mutation'
}
finally {
    if (Test-Path -LiteralPath $caseRoot) {
        Remove-Item -LiteralPath $caseRoot -Recurse -Force
    }
}
