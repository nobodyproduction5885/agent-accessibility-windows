[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $IsWindows) {
    throw 'AgentAccess Windows/UIA validation must run on Windows.'
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    throw 'The .NET SDK is not installed or dotnet is not on PATH.'
}

Push-Location $root
try {
    $sdkConfig = Get-Content .\global.json -Raw | ConvertFrom-Json
    $expected = [Version]$sdkConfig.sdk.version
    $actualText = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) {
        throw 'dotnet --version failed.'
    }

    $actual = [Version]$actualText
    $expectedFeatureBand = [Math]::Floor($expected.Build / 100)
    $actualFeatureBand = [Math]::Floor($actual.Build / 100)
    $compatible = $actual.Major -eq $expected.Major -and
        $actual.Minor -eq $expected.Minor -and
        $actualFeatureBand -eq $expectedFeatureBand -and
        $actual.Build -ge $expected.Build
    if (-not $compatible) {
        throw "global.json requires .NET SDK $expected or a later patch in the same feature band, but dotnet selected $actualText."
    }

    if (-not (Test-Path .\AgentAccess.sln)) {
        throw 'AgentAccess.sln is missing.'
    }

    Write-Host "PASS Windows $([Environment]::OSVersion.VersionString)"
    Write-Host "PASS PowerShell $($PSVersionTable.PSVersion)"
    Write-Host "PASS .NET SDK $actualText"
    Write-Host "PASS repository root $root"
} finally {
    Pop-Location
}
