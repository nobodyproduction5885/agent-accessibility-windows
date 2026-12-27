[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('tree', 'snapshot', 'watch', 'observe', 'windows', 'version', 'help')]
    [string] $Command = 'tree',
    [string] $Title,
    [string] $Process,
    [string] $Handle,
    [ValidateRange(0, 60000)]
    [int] $DelayMs = 0,
    [ValidateRange(100, 60000)]
    [int] $IntervalMs = 750,
    [ValidateRange(1, 40)]
    [int] $MaxDepth = 12,
    [ValidateRange(10, 10000)]
    [int] $MaxElements = 1200,
    [ValidateRange(0, 20000)]
    [int] $MaxValueLength = 4000,
    [ValidateRange(25, 5000)]
    [int] $DebounceMs = 120,
    [ValidateRange(100, 60000)]
    [int] $CaptureTimeoutMs = 5000,
    [ValidateRange(32, 10000)]
    [int] $JournalCapacity = 512,
    [ValidateRange(2, 500)]
    [int] $SnapshotCapacity = 20,
    [ValidateRange(8, 10000)]
    [int] $SignalCapacity = 128,
    [ValidateRange(1, 20)]
    [int] $MaxFailures = 3,
    [switch] $Compact,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]] $RemainingArguments
)

$ErrorActionPreference = 'Stop'

function Convert-PosixInt {
    param(
        [string] $Value,
        [string] $Option,
        [int] $Minimum,
        [int] $Maximum
    )

    [int] $parsed = 0
    if (-not [int]::TryParse($Value, [ref] $parsed) -or $parsed -lt $Minimum -or $parsed -gt $Maximum) {
        throw "$Option must be an integer from $Minimum through $Maximum."
    }

    return $parsed
}

# PowerShell treats the POSIX-style option spelling used in the handoff as
# remaining arguments. Normalize it deliberately so both `-Handle` and
# `--handle` invoke the same safe, bounded CLI surface.
$provided = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$parameterOptionNames = @{
    Title = '--title'; Process = '--process'; Handle = '--handle'; DelayMs = '--delay-ms'
    IntervalMs = '--interval-ms'; MaxDepth = '--max-depth'; MaxElements = '--max-elements'
    MaxValueLength = '--max-value-length'; DebounceMs = '--debounce-ms'
    CaptureTimeoutMs = '--capture-timeout-ms'; JournalCapacity = '--journal-capacity'
    SnapshotCapacity = '--snapshot-capacity'; SignalCapacity = '--signal-capacity'
    MaxFailures = '--max-failures'; Compact = '--compact'
}
foreach ($name in $parameterOptionNames.Keys) {
    if ($PSBoundParameters.ContainsKey($name)) {
        [void] $provided.Add($parameterOptionNames[$name])
    }
}

for ($index = 0; $index -lt $RemainingArguments.Count; $index++) {
    $option = $RemainingArguments[$index].ToLowerInvariant()
    if ($option -notin @('--title', '--process', '--handle', '--delay-ms', '--interval-ms', '--max-depth', '--max-elements', '--max-value-length', '--debounce-ms', '--capture-timeout-ms', '--journal-capacity', '--snapshot-capacity', '--signal-capacity', '--max-failures', '--compact')) {
        throw "Unknown POSIX-style CLI option '$($RemainingArguments[$index])'."
    }

    if (-not $provided.Add($option)) {
        throw "Do not provide $option more than once or combine its PowerShell and POSIX spellings."
    }

    if ($option -eq '--compact') {
        $Compact = $true
        continue
    }

    if ($index + 1 -ge $RemainingArguments.Count) {
        throw "Missing value after $option."
    }

    $value = $RemainingArguments[++$index]
    switch ($option) {
        '--title' { $Title = $value }
        '--process' { $Process = $value }
        '--handle' { $Handle = $value }
        '--delay-ms' { $DelayMs = Convert-PosixInt $value $option 0 60000 }
        '--interval-ms' { $IntervalMs = Convert-PosixInt $value $option 100 60000 }
        '--max-depth' { $MaxDepth = Convert-PosixInt $value $option 1 40 }
        '--max-elements' { $MaxElements = Convert-PosixInt $value $option 10 10000 }
        '--max-value-length' { $MaxValueLength = Convert-PosixInt $value $option 0 20000 }
        '--debounce-ms' { $DebounceMs = Convert-PosixInt $value $option 25 5000 }
        '--capture-timeout-ms' { $CaptureTimeoutMs = Convert-PosixInt $value $option 100 60000 }
        '--journal-capacity' { $JournalCapacity = Convert-PosixInt $value $option 32 10000 }
        '--snapshot-capacity' { $SnapshotCapacity = Convert-PosixInt $value $option 2 500 }
        '--signal-capacity' { $SignalCapacity = Convert-PosixInt $value $option 8 10000 }
        '--max-failures' { $MaxFailures = Convert-PosixInt $value $option 1 20 }
    }
}

$root = Split-Path -Parent $PSScriptRoot
$cliArgs = @($Command)
if ($Title) { $cliArgs += @('--title', $Title) }
if ($Process) { $cliArgs += @('--process', $Process) }
if (-not [string]::IsNullOrWhiteSpace($Handle)) { $cliArgs += @('--handle', $Handle) }
if ($DelayMs -gt 0 -and $Command -ne 'observe') { $cliArgs += @('--delay-ms', $DelayMs.ToString()) }
if ($Command -eq 'watch') { $cliArgs += @('--interval-ms', $IntervalMs.ToString()) }
if ($Command -in @('tree', 'snapshot', 'watch')) {
    $cliArgs += @('--max-depth', $MaxDepth.ToString())
    $cliArgs += @('--max-elements', $MaxElements.ToString())
    $cliArgs += @('--max-value-length', $MaxValueLength.ToString())
}
if ($Command -eq 'observe') {
    $cliArgs += @('--debounce-ms', $DebounceMs.ToString())
    $cliArgs += @('--capture-timeout-ms', $CaptureTimeoutMs.ToString())
    $cliArgs += @('--journal-capacity', $JournalCapacity.ToString())
    $cliArgs += @('--snapshot-capacity', $SnapshotCapacity.ToString())
    $cliArgs += @('--signal-capacity', $SignalCapacity.ToString())
    $cliArgs += @('--max-failures', $MaxFailures.ToString())
    $cliArgs += @('--max-depth', $MaxDepth.ToString())
    $cliArgs += @('--max-elements', $MaxElements.ToString())
    $cliArgs += @('--max-value-length', $MaxValueLength.ToString())
}
if ($Compact) { $cliArgs += '--compact' }

Push-Location $root
try {
    dotnet run --project .\src\AgentAccess.Cli\AgentAccess.Cli.csproj -- @cliArgs
    if ($LASTEXITCODE -ne 0 -and -not ($Command -eq 'observe' -and $LASTEXITCODE -eq 2)) {
        throw 'AgentAccess CLI exited with a failure.'
    }
} finally {
    Pop-Location
}
