[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Read-Required([string] $RelativePath) {
    $path = Join-Path $root $RelativePath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required final v0.8 review source is missing: $RelativePath"
    }
    Get-Content -LiteralPath $path -Raw
}

$runner = Read-Required `
    'src\AgentAccess.Evaluation.Cli\EvaluationLiveRunner.cs'
$actionCall = $runner.IndexOf(
    'action = await TryExecuteSampleActionAsync(',
    [StringComparison]::Ordinal)
$observationStart = $runner.IndexOf(
    'ExternalOperation.ObservationStart',
    [StringComparison]::Ordinal)
if ($actionCall -lt 0 -or $observationStart -lt 0 -or
    $actionCall -lt $observationStart) {
    throw 'Live evaluation must establish an observation baseline before SampleTarget mutation.'
}
if ($runner -match 'IdempotencyKey\(\s*plan\s*\)' -or
    $runner -match 'IdempotencyKey\(EvaluationScenarioPlan\s+plan\)') {
    throw 'Live action idempotency may not be derived from the scenario identifier alone.'
}
if (-not $runner.Contains(
        'EvaluationLimitationCode.WindowAmbiguous',
        [StringComparison]::Ordinal)) {
    throw 'Live target selection must reject ambiguous application windows.'
}
if ($runner -match 'Fingerprint\(\s*plan\.ApplicationAlias,\s*application\.VersionClass,\s*EnvironmentClass\s*\)') {
    throw 'Application fingerprints may not be fabricated from alias and generic class alone.'
}

$comparer = Read-Required `
    'src\AgentAccess.Evaluation\EvaluationComparer.cs'
if ($comparer.Contains(
        'baseline.ApplicationFingerprint is null' + [Environment]::NewLine +
        '        || candidate.ApplicationFingerprint is null',
        [StringComparison]::Ordinal)) {
    throw 'Comparison may not treat an unknown application fingerprint as proven compatible.'
}

$tests = @(
    (Read-Required 'src\AgentAccess.Evaluation.SelfTest\Program.cs'),
    (Read-Required `
        'src\AgentAccess.External.Server.SelfTest\ExternalRuntimeAcceptance.cs')) `
    -join "`n"
foreach ($name in @(
    'live observation begins before SampleTarget mutation',
    'live action idempotency is run and snapshot bound',
    'live runner rejects ambiguous windows',
    'live fingerprints are version bound or absent',
    'comparison rejects application set drift',
    'comparison rejects unproven fingerprints',
    'profile validation rejects tampered application aggregate',
    'profile validation rejects tampered report aggregate',
    'profile validation rejects recommendation finding drift')) {
    if (-not $tests.Contains($name, [StringComparison]::Ordinal)) {
        throw "Required final v0.8 regression is missing: $name"
    }
}

Write-Host 'PASS final v0.8 observation ordering, repeatability, identity, comparison, and report-integrity boundaries'
