[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'AgentAccess.sln'

function Invoke-Step([string] $Label, [scriptblock] $Action) {
    Write-Host "== $Label =="
    & $Action
}

function Invoke-NativeStep([string] $Label, [scriptblock] $Action) {
    Write-Host "== $Label =="
    $global:LASTEXITCODE = 0
    & $Action
    $exitCode = $global:LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "$Label failed with exit code $exitCode."
    }
}

$retainedSuiteScripts = @(
    'self-test.ps1',
    'observation-self-test.ps1',
    'authorization-self-test.ps1',
    'secure-surface-self-test.ps1',
    'approval-desk-self-test.ps1',
    'provider-protocol-self-test.ps1',
    'provider-supervisor-self-test.ps1',
    'provider-runtime-self-test.ps1',
    'developer-view-self-test.ps1',
    'overlay-self-test.ps1',
    'external-protocol-self-test.ps1',
    'external-server-self-test.ps1',
    'mcp-self-test.ps1',
    'credential-self-test.ps1',
    'credential-runtime-acceptance.ps1',
    'onboarding-self-test.ps1',
    'installation-self-test.ps1',
    'setup-runtime-contract-check.ps1',
    'control-center-self-test.ps1',
    'security-check.ps1',
    'authorization-security-check.ps1',
    'provider-security-check.ps1',
    'external-security-check.ps1',
    'installation-contract-check.ps1',
    'installation-security-check.ps1',
    'provider-package-check.ps1',
    'external-package-check.ps1',
    'installation-package-check.ps1',
    'source-evidence-self-test.ps1',
    'external-source-evidence-self-test.ps1',
    'installation-source-evidence-check.ps1',
    'schema-example-check.ps1',
    'observation-schema-example-self-test.ps1')
$v07SuiteScripts = @(
    'release-trust-self-test.ps1',
    'release-promotion-self-test.ps1',
    'application-layer-measurement.ps1',
    'public-repository-contract-self-test.ps1')
$requiredScripts = @(
    'version-v0.7-check.ps1',
    'solution-v0.7-check.ps1',
    'v0.7-documentation-check.ps1',
    'public-readiness-check.ps1',
    'release-trust-check.ps1',
    'release-final-security-check.ps1') + $retainedSuiteScripts + $v07SuiteScripts
foreach ($name in $requiredScripts) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $name) -PathType Leaf)) {
        throw "The canonical v0.7 gate is missing required script: $name"
    }
}

try {
    Invoke-Step 'Version v0.7' {
        & (Join-Path $PSScriptRoot 'version-v0.7-check.ps1')
    }
    Invoke-Step 'Solution v0.7' {
        & (Join-Path $PSScriptRoot 'solution-v0.7-check.ps1')
    }
    Invoke-Step 'Post-v0.6 documentation' {
        & (Join-Path $PSScriptRoot 'v0.7-documentation-check.ps1')
    }
    Invoke-Step 'Public repository contract' {
        & (Join-Path $PSScriptRoot 'public-readiness-check.ps1')
    }
    Invoke-Step 'Release trust source boundary' {
        & (Join-Path $PSScriptRoot 'release-trust-check.ps1')
    }
    Invoke-Step 'Final manifest timestamp and trust-state boundary' {
        & (Join-Path $PSScriptRoot 'release-final-security-check.ps1')
    }
    Invoke-Step 'Installation authority convergence' {
        & (Join-Path $PSScriptRoot 'installation-authority-check.ps1')
    }
    Invoke-Step 'Setup fixed argument contract' {
        & (Join-Path $PSScriptRoot 'setup-contract-check.ps1')
    }
    Invoke-Step 'Retained post-acceptance source review' {
        & (Join-Path $PSScriptRoot 'v0.6-review-gap-check.ps1')
    }
    Invoke-Step 'Control Center installed-client state' {
        & (Join-Path $PSScriptRoot 'control-center-state-check.ps1')
    }
    Invoke-Step 'Environment' {
        & (Join-Path $PSScriptRoot 'doctor.ps1')
    }
    Invoke-NativeStep 'Restore' { dotnet restore $solution }
    Invoke-NativeStep 'Formatting' {
        dotnet format $solution --verify-no-changes --no-restore
    }
    Invoke-NativeStep 'Release build' {
        dotnet build $solution -c Release --no-restore --nologo
    }

    foreach ($script in $retainedSuiteScripts) {
        Invoke-Step "retained $script" {
            & (Join-Path $PSScriptRoot $script)
        }
    }
    foreach ($script in $v07SuiteScripts) {
        Invoke-Step $script {
            & (Join-Path $PSScriptRoot $script)
        }
    }

    Invoke-Step 'PowerShell parser' {
        $failed = @()
        $scripts = Get-ChildItem -LiteralPath $PSScriptRoot `
            -Filter '*.ps1' -File
        foreach ($script in $scripts) {
            $tokens = $null
            $errors = $null
            [void][Management.Automation.Language.Parser]::ParseFile(
                $script.FullName,
                [ref]$tokens,
                [ref]$errors)
            if ($errors.Count -ne 0) {
                $failed += "$($script.Name): $($errors.Message -join '; ')"
            }
        }
        if ($failed.Count -ne 0) {
            throw "PowerShell parser failures: $($failed -join ' | ')"
        }
        Write-Host "PASS PowerShell parser: $($scripts.Count) scripts"
    }

    $analyzer = Get-Module -ListAvailable -Name PSScriptAnalyzer |
        Sort-Object Version -Descending |
        Select-Object -First 1
    if ($null -eq $analyzer) {
        Write-Warning 'PSScriptAnalyzer is not installed; analyzer execution is not claimed.'
    }
    else {
        Invoke-Step 'PSScriptAnalyzer' {
            Import-Module $analyzer.Path -Force
            $findings = Invoke-ScriptAnalyzer -Path $PSScriptRoot -Recurse
            if ($findings) {
                throw ($findings | Format-Table -AutoSize | Out-String)
            }
            Write-Host 'PASS PSScriptAnalyzer'
        }
    }

    Invoke-Step 'JSON syntax' {
        $jsonFiles = @(
            Get-ChildItem -LiteralPath (Join-Path $root 'schemas') `
                -Filter '*.json' -File
            Get-ChildItem -LiteralPath (Join-Path $root 'examples') `
                -Filter '*.json' -File)
        foreach ($file in $jsonFiles) {
            $null = Get-Content -LiteralPath $file.FullName -Raw |
                ConvertFrom-Json -AsHashtable -NoEnumerate
        }
        Write-Host "PASS JSON syntax: $($jsonFiles.Count) files"
    }
    Invoke-NativeStep 'Git diff check' { git -C $root diff --check }
    Write-Host "PASS v0.7 canonical private quality gate with $($retainedSuiteScripts.Count) retained suite scripts and $($v07SuiteScripts.Count) v0.7 suite scripts"
}
finally {
    foreach ($name in @(
        'AGENTACCESS_INSTALL_PRODUCT_ROOT',
        'AGENTACCESS_INSTALL_STATE_ROOT',
        'AGENTACCESS_SIGNER_POLICY',
        'AGENTACCESS_SIGNING_CERTIFICATE_THUMBPRINT',
        'AGENTACCESS_RELEASE_POLICY_AUTHORITY',
        'AGENTACCESS_PRODUCTION_SIGNER_POLICY',
        'AGENTACCESS_SIGNER_REVOCATION',
        'AGENTACCESS_MCP_CREDENTIAL_TARGET',
        'AGENTACCESS_SETUP_BUNDLE',
        'AGENTACCESS_SETUP_OPERATION')) {
        [Environment]::SetEnvironmentVariable($name, $null, 'Process')
    }
}
