[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateRange(1, [long]::MaxValue)]
    [long] $Handle,

    [Parameter(Mandatory)]
    [string] $Token,

    [string] $BaseUrl = 'http://127.0.0.1:8765'
)

$ErrorActionPreference = 'Stop'

if ($Token.Length -lt 32) {
    throw 'Token must contain at least 32 characters.'
}

$base = $BaseUrl.TrimEnd('/')
$headers = @{ 'X-AgentAccess-Token' = $Token }

function Assert-That {
    param(
        [Parameter(Mandatory)] [bool] $Condition,
        [Parameter(Mandatory)] [string] $Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

function Invoke-JsonRequest {
    param(
        [Parameter(Mandatory)] [string] $Method,
        [Parameter(Mandatory)] [string] $Uri,
        [hashtable] $Headers,
        [object] $Body
    )

    $parameters = @{
        Method = $Method
        Uri = $Uri
        SkipHttpErrorCheck = $true
    }
    if ($null -ne $Headers) {
        $parameters.Headers = $Headers
    }
    if ($null -ne $Body) {
        $parameters.ContentType = 'application/json'
        $parameters.Body = $Body | ConvertTo-Json -Depth 12 -Compress
    }

    $response = Invoke-WebRequest @parameters
    $content = if ([string]::IsNullOrWhiteSpace($response.Content)) {
        $null
    } else {
        $response.Content | ConvertFrom-Json -Depth 100
    }

    [pscustomobject]@{
        StatusCode = [int]$response.StatusCode
        Content = $content
        Headers = $response.Headers
    }
}

function Get-SyntheticSnapshot {
    $response = Invoke-JsonRequest `
        -Method 'POST' `
        -Uri "$base/v1/snapshots/window/$Handle"
    Assert-That ($response.StatusCode -eq 200) 'Synthetic snapshot capture failed.'
    Assert-That ($null -ne $response.Content.snapshot) 'Synthetic snapshot response was missing the snapshot.'
    return $response.Content.snapshot
}

function Get-ElementByAutomationId {
    param(
        [Parameter(Mandatory)] $Snapshot,
        [Parameter(Mandatory)] [string] $AutomationId
    )

    $element = $null
    foreach ($candidate in $Snapshot.elements) {
        if ($candidate.automationId -eq $AutomationId) {
            $element = $candidate
            break
        }
    }
    Assert-That ($null -ne $element) "Synthetic element '$AutomationId' was not captured."
    return $element
}

function New-ActionRequest {
    param(
        [Parameter(Mandatory)] $Snapshot,
        [Parameter(Mandatory)] $Element,
        [Parameter(Mandatory)] [string] $Action,
        [string] $Value,
        [bool] $Confirmed = $false
    )

    $request = [ordered]@{
        schemaVersion = '1.0'
        snapshotId = [string]$Snapshot.id
        elementId = [string]$Element.id
        action = $Action
        confirmed = $Confirmed
    }
    if ($PSBoundParameters.ContainsKey('Value')) {
        $request.value = $Value
    }
    return $request
}

function Invoke-Preview {
    param([Parameter(Mandatory)] [hashtable] $Request)

    return Invoke-JsonRequest `
        -Method 'POST' `
        -Uri "$base/v1/actions/preview" `
        -Body $Request
}

function Invoke-Action {
    param(
        [Parameter(Mandatory)] [hashtable] $Request,
        [switch] $WithoutToken
    )

    return Invoke-JsonRequest `
        -Method 'POST' `
        -Uri "$base/v1/actions" `
        -Headers $(if ($WithoutToken) { $null } else { $headers }) `
        -Body $Request
}

function Assert-PreviewDecision {
    param(
        [Parameter(Mandatory)] [hashtable] $Request,
        [Parameter(Mandatory)] [string] $ExpectedDecision
    )

    $preview = Invoke-Preview $Request
    Assert-That ($preview.StatusCode -eq 200) 'Action preview did not return HTTP 200.'
    Assert-That ($preview.Content.decision.decision -eq $ExpectedDecision) `
        "Expected '$ExpectedDecision' for synthetic action '$($Request.action)'; received '$($preview.Content.decision.decision)'."
}

$health = Invoke-RestMethod "$base/v1/health"
Assert-That ($health.actionsEnabled) 'Start the API with actions enabled before running action-smoke.ps1.'

$windows = Invoke-RestMethod "$base/v1/windows"
$window = $null
foreach ($candidate in $windows) {
    if ([long]$candidate.nativeWindowHandle -eq $Handle) {
        $window = $candidate
        break
    }
}
Assert-That ($null -ne $window) 'The requested synthetic handle is not a live top-level window.'
Assert-That ($window.processName -eq 'AgentAccess.SampleTarget') `
    'action-smoke.ps1 is restricted to the synthetic AgentAccess Sample Target.'

$snapshot = Get-SyntheticSnapshot
$initialRegistry = (Invoke-RestMethod "$base/").activeRegistrySnapshotId
Assert-That ($initialRegistry -eq $snapshot.id) 'Explicit synthetic capture did not publish the action registry.'

$project = Get-ElementByAutomationId $snapshot 'ProjectName'
$focus = New-ActionRequest $snapshot $project 'focus'
Assert-PreviewDecision $focus 'allow'
$unauthorized = Invoke-Action $focus -WithoutToken
Assert-That ($unauthorized.StatusCode -eq 401) 'Actions without the temporary token were not rejected.'
$focusResult = Invoke-Action $focus
Assert-That ($focusResult.StatusCode -eq 200 -and $focusResult.Content.result.succeeded) `
    'A safe Focus action did not succeed.'

$stale = Invoke-Action $focus
Assert-That ($stale.StatusCode -eq 403 -and $stale.Content.decision.decision -eq 'deny') `
    'A post-action stale snapshot was not denied.'

$snapshot = Get-SyntheticSnapshot
$project = Get-ElementByAutomationId $snapshot 'ProjectName'
$syntheticProjectValue = "Synthetic validation $([Guid]::NewGuid().ToString('N'))"
$setValue = New-ActionRequest $snapshot $project 'setValue' -Value $syntheticProjectValue
Assert-PreviewDecision $setValue 'requireConfirmation'
$unconfirmed = Invoke-Action $setValue
Assert-That ($unconfirmed.StatusCode -eq 409) 'An unconfirmed SetValue action was not held.'
$setValue.confirmed = $true
$setValueResult = Invoke-Action $setValue
Assert-That ($setValueResult.StatusCode -eq 200 -and $setValueResult.Content.result.succeeded) `
    'Confirmed synthetic SetValue did not succeed.'
$verifiedProject = Get-ElementByAutomationId $setValueResult.Content.snapshot 'ProjectName'
Assert-That ($verifiedProject.value -eq $syntheticProjectValue) `
    'Post-action capture did not verify the synthetic SetValue result.'
$valueChange = $null
foreach ($change in $setValueResult.Content.diff.changedElements) {
    if ($change.elementId -eq $project.id -and $change.fields -contains 'value') {
        $valueChange = $change
        break
    }
}
Assert-That ($null -ne $setValueResult.Content.diff -and $null -ne $valueChange) `
    'The semantic diff did not identify the synthetic property change.'

$snapshot = Get-SyntheticSnapshot
$toggle = Get-ElementByAutomationId $snapshot 'EnableAgents'
$toggleWithoutTarget = New-ActionRequest $snapshot $toggle 'toggle'
Assert-PreviewDecision $toggleWithoutTarget 'deny'
$toggleOn = New-ActionRequest $snapshot $toggle 'toggle' -Value 'on' -Confirmed $true
Assert-PreviewDecision $toggleOn 'allow'
$toggleResult = Invoke-Action $toggleOn
Assert-That ($toggleResult.StatusCode -eq 200 -and $toggleResult.Content.result.succeeded) `
    'Confirmed deterministic Toggle did not succeed.'
$verifiedToggle = Get-ElementByAutomationId $toggleResult.Content.snapshot 'EnableAgents'
Assert-That ($verifiedToggle.state.toggleState -eq 'on') `
    'Post-action capture did not verify the toggle state.'

$snapshot = Get-SyntheticSnapshot
$range = Get-ElementByAutomationId $snapshot 'Confidence'
$rangeRequest = New-ActionRequest $snapshot $range 'setRangeValue' -Value '60' -Confirmed $true
Assert-PreviewDecision $rangeRequest 'allow'
$rangeResult = Invoke-Action $rangeRequest
Assert-That ($rangeResult.StatusCode -eq 200 -and $rangeResult.Content.result.succeeded) `
    'Confirmed in-range SetRangeValue did not succeed.'
$verifiedRange = Get-ElementByAutomationId $rangeResult.Content.snapshot 'Confidence'
Assert-That ($verifiedRange.state.rangeValue -eq 60) `
    'Post-action capture did not verify the range value.'

$snapshot = Get-SyntheticSnapshot
$expander = Get-ElementByAutomationId $snapshot 'AdvancedOptions'
$expand = New-ActionRequest $snapshot $expander 'expand'
Assert-PreviewDecision $expand 'allow'
$expandResult = Invoke-Action $expand
Assert-That ($expandResult.StatusCode -eq 200 -and $expandResult.Content.result.succeeded) `
    'Reversible Expand did not succeed.'
$verifiedExpander = Get-ElementByAutomationId $expandResult.Content.snapshot 'AdvancedOptions'
Assert-That ($verifiedExpander.state.expandCollapseState -eq 'expanded') `
    'Post-action capture did not verify the expanded structure.'

$snapshot = Get-SyntheticSnapshot
$disabled = Get-ElementByAutomationId $snapshot 'DisabledExample'
$disabledAction = New-ActionRequest $snapshot $disabled 'invoke' -Confirmed $true
Assert-PreviewDecision $disabledAction 'deny'

$readOnly = Get-ElementByAutomationId $snapshot 'Log'
$readOnlyAction = New-ActionRequest $snapshot $readOnly 'setValue' -Value 'must not write' -Confirmed $true
Assert-PreviewDecision $readOnlyAction 'deny'

$password = Get-ElementByAutomationId $snapshot 'SyntheticPassword'
Assert-That ($password.state.password -and $null -eq $password.value) `
    'The synthetic password control was not redacted.'
$passwordAction = New-ActionRequest $snapshot $password 'setValue' -Value 'synthetic-only'
Assert-PreviewDecision $passwordAction 'requireConfirmation'

$sensitive = Get-ElementByAutomationId $snapshot 'DeleteSampleRecord'
$sensitiveAction = New-ActionRequest $snapshot $sensitive 'invoke'
Assert-PreviewDecision $sensitiveAction 'requireConfirmation'

$snapshot = Get-SyntheticSnapshot
$selectable = $null
foreach ($candidate in $snapshot.elements) {
    if ($candidate.supportedActions -contains 'select' -and $candidate.state.enabled) {
        $selectable = $candidate
        break
    }
}
Assert-That ($null -ne $selectable) 'No synthetic selection item was captured.'
$select = New-ActionRequest $snapshot $selectable 'select'
Assert-PreviewDecision $select 'allow'
$selectResult = Invoke-Action $select
Assert-That ($selectResult.StatusCode -eq 200 -and $selectResult.Content.result.succeeded) `
    'Reversible Select did not succeed.'

$snapshot = Get-SyntheticSnapshot
$run = Get-ElementByAutomationId $snapshot 'RunAction'
$invoke = New-ActionRequest $snapshot $run 'invoke'
Assert-PreviewDecision $invoke 'requireConfirmation'
$invoke.confirmed = $true
$invokeResult = Invoke-Action $invoke
Assert-That ($invokeResult.StatusCode -eq 200 -and $invokeResult.Content.result.succeeded) `
    'Confirmed synthetic Invoke did not succeed.'
$verifiedProgress = Get-ElementByAutomationId $invokeResult.Content.snapshot 'Progress'
Assert-That ($verifiedProgress.state.rangeValue -gt 0) `
    'Post-action capture did not verify synthetic progress.'

Write-Host 'PASS temporary-token enforcement'
Write-Host 'PASS explicit registry capture and stale-action invalidation'
Write-Host 'PASS safe focus, property, toggle, range, expansion, selection, and synthetic invoke actions'
Write-Host 'PASS post-action verification captures and semantic diff'
Write-Host 'PASS password redaction and disabled/read-only policy denials'
Write-Host 'PASS mutating and sensitive confirmation holds'
