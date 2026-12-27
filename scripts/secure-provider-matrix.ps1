[CmdletBinding()]
param(
    [ValidateRange(10, 120)]
    [int] $StartupTimeoutSeconds = 30,
    [ValidateRange(5, 60)]
    [int] $ObservationTimeoutSeconds = 20,
    [string] $InstalledProductRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

Add-Type -AssemblyName System.Net.Http

function Assert-MatrixCondition {
    param(
        [Parameter(Mandatory)][bool] $Condition,
        [Parameter(Mandatory)][string] $Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

function Invoke-AdminCommand {
    param(
        [Parameter(Mandatory)][string] $Command,
        [string[]] $Arguments = @()
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $script:dotnetPath
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add($script:adminDll)
    $start.ArgumentList.Add($Command)
    foreach ($argument in $Arguments) {
        $start.ArgumentList.Add([string]$argument)
    }

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        Assert-MatrixCondition `
            -Condition $process.Start() `
            -Message 'The local authorization administrator did not start.'
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $text = $stdout.GetAwaiter().GetResult()
        $null = $stderr.GetAwaiter().GetResult()
        Assert-MatrixCondition `
            -Condition ($process.ExitCode -eq 0) `
            -Message "The local authorization administrator failed during $Command."
        try {
            return $text | ConvertFrom-Json -Depth 100
        } catch {
            throw "The local authorization administrator returned malformed JSON during $Command."
        }
    } finally {
        $process.Dispose()
    }
}

function New-MatrixHttpRequest {
    param(
        [Parameter(Mandatory)][string] $Method,
        [Parameter(Mandatory)][string] $Uri,
        $Credential,
        $Body
    )

    $request = [System.Net.Http.HttpRequestMessage]::new(
        [System.Net.Http.HttpMethod]::new($Method),
        $Uri)
    if ($null -ne $Credential) {
        $null = $request.Headers.TryAddWithoutValidation(
            'X-AgentAccess-Client-Id',
            [string]$Credential.clientId)
        $null = $request.Headers.TryAddWithoutValidation(
            'X-AgentAccess-Client-Secret',
            [string]$Credential.secret)
    }
    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 100 -Compress
        $request.Content = [System.Net.Http.StringContent]::new(
            $json,
            [System.Text.Encoding]::UTF8,
            'application/json')
    }
    return $request
}

function Invoke-MatrixHttp {
    param(
        [Parameter(Mandatory)][string] $Method,
        [Parameter(Mandatory)][string] $Uri,
        $Credential,
        $Body,
        [int] $TimeoutSeconds = 30
    )

    $request = New-MatrixHttpRequest `
        -Method $Method `
        -Uri $Uri `
        -Credential $Credential `
        -Body $Body
    $cancellation = [System.Threading.CancellationTokenSource]::new(
        [TimeSpan]::FromSeconds($TimeoutSeconds))
    try {
        $response = $script:httpClient.SendAsync(
            $request,
            [System.Net.Http.HttpCompletionOption]::ResponseContentRead,
            $cancellation.Token).GetAwaiter().GetResult()
        try {
            $raw = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $json = $null
            $mediaType = [string]$response.Content.Headers.ContentType.MediaType
            if (-not [string]::IsNullOrWhiteSpace($raw) -and
                ($mediaType -eq 'application/json' -or $mediaType.EndsWith('+json'))) {
                try {
                    $json = $raw | ConvertFrom-Json -Depth 100
                } catch {
                    throw 'A Secure API JSON response was malformed.'
                }
            }
            return [pscustomobject]@{
                StatusCode = [int]$response.StatusCode
                Json = $json
            }
        } finally {
            $response.Dispose()
        }
    } finally {
        $cancellation.Dispose()
        $request.Dispose()
    }
}

function Assert-MatrixHttp {
    param(
        [Parameter(Mandatory)] $Response,
        [Parameter(Mandatory)][int] $ExpectedStatus,
        [Parameter(Mandatory)][string] $Operation
    )

    if ($Response.StatusCode -ne $ExpectedStatus) {
        $errorCode = $Response.Json?.PSObject.Properties['errorCode']?.Value
        $safeCode = if ([string]$errorCode -match '^[A-Z][A-Z0-9_]{0,95}$') {
            [string]$errorCode
        } else {
            'NONE'
        }
        throw "$Operation returned Secure API status $($Response.StatusCode) with code $safeCode."
    }
}

function Get-PrivacySafeProviderHealth {
    param(
        [Parameter(Mandatory)][string] $Operation,
        $Credential = $script:ownerCredential
    )

    $response = Invoke-MatrixHttp `
        -Method GET `
        -Uri "$($script:baseUrl)/v1/provider/health" `
        -Credential $Credential
    Assert-MatrixHttp $response 200 $Operation

    $health = $response.Json
    $state = [string]$health.state
    $allowedStates = @(
        'stopped',
        'starting',
        'ready',
        'degraded',
        'restarting',
        'faulted',
        'stopping')
    Assert-MatrixCondition `
        -Condition ($state -in $allowedStates) `
        -Message "$Operation returned an unknown provider state."

    $generation = [long]$health.generation
    $activeRequests = [int]$health.activeRequests
    $activeObservations = [int]$health.activeObservations
    $restartCount = [int]$health.restartCount
    $restartBudgetRemaining = [int]$health.restartBudgetRemaining
    Assert-MatrixCondition `
        -Condition ($generation -ge 0 -and
            $activeRequests -ge 0 -and
            $activeObservations -ge 0 -and
            $restartCount -ge 0 -and
            $restartBudgetRemaining -ge 0) `
        -Message "$Operation returned an invalid bounded provider counter."
    Assert-MatrixCondition `
        -Condition ($health.packageIdentityVerified -is [bool]) `
        -Message "$Operation returned an invalid package-identity result."

    $lastFailureCode = $null
    if ($null -ne $health.lastFailureCode) {
        $candidate = [string]$health.lastFailureCode
        Assert-MatrixCondition `
            -Condition ($candidate -match '^[A-Z][A-Z0-9_]{0,95}$') `
            -Message "$Operation returned a non-generic provider failure code."
        $lastFailureCode = $candidate
    }

    # Deliberately omit worker PID, timestamps, and any target or UI data.
    return [ordered]@{
        state = $state
        generation = $generation
        activeRequests = $activeRequests
        activeObservations = $activeObservations
        restartCount = $restartCount
        restartBudgetRemaining = $restartBudgetRemaining
        lastFailureCode = $lastFailureCode
        packageIdentityVerified = [bool]$health.packageIdentityVerified
    }
}

function Get-FreeLoopbackPort {
    $listener = [System.Net.Sockets.TcpListener]::new(
        [System.Net.IPAddress]::Loopback,
        0)
    try {
        $listener.Start()
        return ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    } finally {
        $listener.Stop()
    }
}

function Start-MatrixSecureApi {
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $script:dotnetPath
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add($script:secureApiDll)
    $start.Environment['AGENTACCESS_SECURE_URLS'] = $script:baseUrl
    $start.Environment['AGENTACCESS_AUTH_STORE'] = $script:storePath
    $start.Environment['AGENTACCESS_AUDIT_PATH'] = $script:auditPath
    $start.Environment['AGENTACCESS_SECURE_ENABLE_ACTIONS'] = '0'
    $start.Environment['DOTNET_ENVIRONMENT'] = 'Production'
    $start.Environment['ASPNETCORE_ENVIRONMENT'] = 'Production'

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $start
    Assert-MatrixCondition `
        -Condition $process.Start() `
        -Message 'The scoped Secure API did not start.'
    $script:secureApi = [pscustomobject]@{
        Process = $process
        StandardOutput = $process.StandardOutput.ReadToEndAsync()
        StandardError = $process.StandardError.ReadToEndAsync()
    }

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($StartupTimeoutSeconds)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        if ($process.HasExited) {
            throw 'The scoped Secure API exited during startup.'
        }
        try {
            $health = Invoke-MatrixHttp `
                -Method GET `
                -Uri "$($script:baseUrl)/v1/health" `
                -TimeoutSeconds 2
            if ($health.StatusCode -eq 200) {
                Assert-MatrixCondition `
                    -Condition ($health.Json.actionsEnabled -eq $false) `
                    -Message 'The provider matrix requires Secure API actions to remain disabled.'
                return
            }
        } catch {
            $null = $_
        }
        Start-Sleep -Milliseconds 100
    }
    throw 'The scoped Secure API did not become ready in time.'
}

function Stop-MatrixSecureApi {
    if ($null -eq $script:secureApi) {
        return
    }
    try {
        if (-not $script:secureApi.Process.HasExited) {
            $script:secureApi.Process.Kill($true)
            $script:secureApi.Process.WaitForExit(10000) | Out-Null
        }
    } finally {
        try {
            $null = $script:secureApi.StandardOutput.GetAwaiter().GetResult()
        } catch {
            $null = $_
        }
        try {
            $null = $script:secureApi.StandardError.GetAwaiter().GetResult()
        } catch {
            $null = $_
        }
        $script:secureApi.Process.Dispose()
        $script:secureApi = $null
    }
}

function Get-OwnerWindows {
    $response = Invoke-MatrixHttp `
        -Method GET `
        -Uri "$($script:baseUrl)/v1/windows" `
        -Credential $script:ownerCredential
    Assert-MatrixHttp $response 200 'Owner window enumeration'
    return @($response.Json)
}

function Get-MatchingWindows {
    param([Parameter(Mandatory)] $Row)

    $expected = @($Row.ProcessNames)
    return @(Get-OwnerWindows | Where-Object {
        $candidateName = [string]$_.processName
        -not [string]::IsNullOrWhiteSpace([string]$_.title) -and
        @($expected | Where-Object {
            [string]::Equals(
                $_,
                $candidateName,
                [System.StringComparison]::OrdinalIgnoreCase)
        }).Count -gt 0
    } | Sort-Object zOrder, processId, nativeWindowHandle)
}

function Get-ProcessIdsByName {
    param([Parameter(Mandatory)][string[]] $Names)

    $ids = [System.Collections.Generic.HashSet[int]]::new()
    foreach ($name in $Names) {
        foreach ($process in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
            $null = $ids.Add($process.Id)
        }
    }
    return ,$ids
}

function Find-FirstExistingFile {
    param([Parameter(Mandatory)][string[]] $Candidates)

    foreach ($candidate in $Candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and
            (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return $candidate
        }
    }
    return $null
}

function Start-VisibleMatrixApplication {
    param(
        [Parameter(Mandatory)][string] $FilePath,
        [string] $Arguments
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $FilePath
    $start.UseShellExecute = $true
    if (-not [string]::IsNullOrWhiteSpace($Arguments)) {
        $start.Arguments = $Arguments
    }
    try {
        return [System.Diagnostics.Process]::Start($start)
    } catch {
        throw 'A required provider-matrix application could not be launched.'
    }
}

function Start-MatrixApplication {
    param([Parameter(Mandatory)] $Row)

    switch ($Row.Key) {
        'Notepad' {
            return Start-VisibleMatrixApplication `
                -FilePath (Join-Path $env:WINDIR 'System32/notepad.exe')
        }
        'FileExplorer' {
            return Start-VisibleMatrixApplication `
                -FilePath (Join-Path $env:WINDIR 'explorer.exe')
        }
        'Settings' {
            return Start-VisibleMatrixApplication -FilePath 'ms-settings:'
        }
        'MicrosoftEdge' {
            $edge = Find-FirstExistingFile @(
                (Join-Path ${env:ProgramFiles(x86)} 'Microsoft/Edge/Application/msedge.exe'),
                (Join-Path $env:ProgramFiles 'Microsoft/Edge/Application/msedge.exe'),
                (Join-Path $env:LOCALAPPDATA 'Microsoft/Edge/Application/msedge.exe'))
            Assert-MatrixCondition `
                -Condition ($null -ne $edge) `
                -Message 'Microsoft Edge is not installed for its required provider-matrix row.'
            return Start-VisibleMatrixApplication `
                -FilePath $edge `
                -Arguments '--new-window about:blank'
        }
        'VisualStudioCode' {
            $code = Find-FirstExistingFile @(
                (Join-Path $env:LOCALAPPDATA 'Programs/Microsoft VS Code/Code.exe'),
                (Join-Path $env:ProgramFiles 'Microsoft VS Code/Code.exe'),
                (Join-Path ${env:ProgramFiles(x86)} 'Microsoft VS Code/Code.exe'))
            Assert-MatrixCondition `
                -Condition ($null -ne $code) `
                -Message 'VS Code is not installed for its required provider-matrix row.'
            return Start-VisibleMatrixApplication `
                -FilePath $code `
                -Arguments '--new-window'
        }
        'GitHubDesktop' {
            $candidates = [System.Collections.Generic.List[string]]::new()
            $candidates.Add((Join-Path $env:LOCALAPPDATA 'GitHubDesktop/GitHubDesktop.exe'))
            $githubRoot = Join-Path $env:LOCALAPPDATA 'GitHubDesktop'
            if (Test-Path -LiteralPath $githubRoot -PathType Container) {
                foreach ($directory in @(Get-ChildItem `
                    -LiteralPath $githubRoot `
                    -Directory `
                    -Filter 'app-*' | Sort-Object Name -Descending)) {
                    $candidates.Add((Join-Path $directory.FullName 'GitHubDesktop.exe'))
                }
            }
            $github = Find-FirstExistingFile -Candidates $candidates.ToArray()
            Assert-MatrixCondition `
                -Condition ($null -ne $github) `
                -Message 'GitHub Desktop is not installed for its required Electron row.'
            return Start-VisibleMatrixApplication -FilePath $github
        }
        'Calculator' {
            return Start-VisibleMatrixApplication `
                -FilePath (Join-Path $env:WINDIR 'System32/calc.exe')
        }
        default {
            throw 'Unknown provider-matrix row.'
        }
    }
}

function Resolve-MatrixWindow {
    param([Parameter(Mandatory)] $Row)

    $candidates = @(Get-MatchingWindows $Row)
    if ($candidates.Count -gt 0) {
        return [pscustomobject]@{
            Window = $candidates[0]
            Reused = $true
            BeforeProcessIds = Get-ProcessIdsByName $Row.ProcessNames
        }
    }

    $before = Get-ProcessIdsByName $Row.ProcessNames
    $beforeWindowHandles = [System.Collections.Generic.HashSet[long]]::new()
    foreach ($existingWindow in @(Get-OwnerWindows)) {
        $null = $beforeWindowHandles.Add(
            [long]$existingWindow.nativeWindowHandle)
    }
    $launcher = Start-MatrixApplication $Row
    if ($null -ne $launcher) {
        $script:launcherProcesses.Add($launcher)
    }
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($StartupTimeoutSeconds)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 200
        $ownerWindows = @(Get-OwnerWindows)
        $candidates = @($ownerWindows | Where-Object {
            $candidateName = [string]$_.processName
            @($Row.ProcessNames | Where-Object {
                [string]::Equals(
                    $_,
                    $candidateName,
                    [System.StringComparison]::OrdinalIgnoreCase)
            }).Count -gt 0
        })
        if ($Row.Key -eq 'Calculator') {
            $newWindows = @($ownerWindows | Where-Object {
                -not $beforeWindowHandles.Contains(
                    [long]$_.nativeWindowHandle) -and
                -not [string]::IsNullOrWhiteSpace([string]$_.title)
            })
            if ($newWindows.Count -eq 1) {
                $candidates = $newWindows
            }
        }
        if ($candidates.Count -gt 0) {
            $newCandidates = @($candidates | Where-Object {
                -not $before.Contains([int]$_.processId)
            })
            return [pscustomobject]@{
                Window = if ($newCandidates.Count -gt 0) {
                    $newCandidates[0]
                } else {
                    $candidates[0]
                }
                Reused = $false
                BeforeProcessIds = $before
            }
        }
    }
    throw "The required $($Row.Key) provider-matrix row did not expose a capturable window."
}

function Register-OwnedApplicationProcesses {
    param(
        [Parameter(Mandatory)] $Row,
        [Parameter(Mandatory)] $Resolution
    )

    if ($Resolution.Reused -or -not $Row.CleanupAllowed) {
        return
    }
    $id = [int]$Resolution.Window.processId
    if ($Resolution.BeforeProcessIds.Contains($id)) {
        return
    }

    $processName = [string]$Resolution.Window.processName
    if ([string]::Equals(
        $processName,
        'ApplicationFrameHost',
        [System.StringComparison]::OrdinalIgnoreCase)) {
        # ApplicationFrameHost is a shared Windows host boundary. Never infer
        # ownership of it merely because the matrix launched a Calculator row.
        $script:safetyRetainedProcessCount++
        return
    }

    # Track only the exact process that owns the selected, newly observed
    # matrix window. Same-name processes created by the user remain untouched.
    $script:ownedProcessIds[$id] = @($processName)
}

function Stop-OwnedMatrixApplications {
    foreach ($entry in @($script:ownedProcessIds.GetEnumerator())) {
        try {
            $process = [System.Diagnostics.Process]::GetProcessById([int]$entry.Key)
            $expectedNames = @($entry.Value)
            if (@($expectedNames | Where-Object {
                [string]::Equals(
                    $_,
                    $process.ProcessName,
                    [System.StringComparison]::OrdinalIgnoreCase)
            }).Count -gt 0) {
                $process.Kill($false)
                $process.WaitForExit(5000) | Out-Null
            }
            $process.Dispose()
        } catch [System.ArgumentException] {
            $null = $_
        } catch [System.InvalidOperationException] {
            $null = $_
        }
    }
}

function Add-ExactReadGrant {
    param([Parameter(Mandatory)] $Window)

    $body = [ordered]@{
        clientId = [string]$script:readCredential.clientId
        effect = 'allow'
        capabilities = 'windowsRead, snapshotCapture, snapshotRead, observationManage'
        scope = [ordered]@{
            # Window titles are mutable provider data (notably during Electron
            # startup). Bind the grant to the exact resolved HWND owner and
            # handle so title churn cannot invalidate the otherwise identical
            # target between enumeration and capture.
            processNames = @([string]$Window.processName)
            nativeWindowHandles = @([long]$Window.nativeWindowHandle)
        }
        approvalRequirement = 'none'
        description = 'Privacy-safe read-only provider matrix.'
        schemaVersion = '1.0'
    }
    $response = Invoke-MatrixHttp `
        -Method POST `
        -Uri "$($script:baseUrl)/v1/authorization/grants" `
        -Credential $script:ownerCredential `
        -Body $body
    Assert-MatrixHttp $response 201 'Exact provider-matrix grant creation'
    $null = $script:allowedHandles.Add([long]$Window.nativeWindowHandle)
}

function Assert-ScopedWindowDisclosure {
    param([Parameter(Mandatory)] $Window)

    $response = Invoke-MatrixHttp `
        -Method GET `
        -Uri "$($script:baseUrl)/v1/windows" `
        -Credential $script:readCredential
    Assert-MatrixHttp $response 200 'Scoped provider-matrix window enumeration'
    foreach ($window in @($response.Json)) {
        Assert-MatrixCondition `
            -Condition $script:allowedHandles.Contains(
                [long]$window.nativeWindowHandle) `
            -Message 'The scoped read-only client received an ungranted window.'
    }

    $selected = @($response.Json | Where-Object {
        [long]$_.nativeWindowHandle -eq [long]$Window.nativeWindowHandle
    })
    Assert-MatrixCondition `
        -Condition ($selected.Count -eq 1 -and
            [int]$selected[0].processId -eq [int]$Window.processId -and
            [string]::Equals(
                [string]$selected[0].processName,
                [string]$Window.processName,
                [System.StringComparison]::OrdinalIgnoreCase)) `
        -Message 'The exact process-and-handle grant did not disclose its selected window.'
}

function Invoke-WindowCapture {
    param([Parameter(Mandatory)] $Window)

    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $response = Invoke-MatrixHttp `
        -Method POST `
        -Uri "$($script:baseUrl)/v1/snapshots/window/$([long]$Window.nativeWindowHandle)" `
        -Credential $script:readCredential `
        -TimeoutSeconds 30
    $stopwatch.Stop()
    Assert-MatrixHttp $response 200 'Scoped provider capture'
    Assert-MatrixCondition `
        -Condition ([long]$response.Json.snapshot.window.nativeWindowHandle -eq
            [long]$Window.nativeWindowHandle) `
        -Message 'A provider capture returned a different native window.'
    return [pscustomobject]@{
        Snapshot = $response.Json.snapshot
        DurationMs = [Math]::Round($stopwatch.Elapsed.TotalMilliseconds, 2)
    }
}

function Wait-MatrixObservation {
    param(
        [Parameter(Mandatory)][string] $SessionId,
        [Parameter(Mandatory)][long] $MinimumCaptures
    )

    $escaped = [Uri]::EscapeDataString($SessionId)
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($ObservationTimeoutSeconds)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        $response = Invoke-MatrixHttp `
            -Method GET `
            -Uri "$($script:baseUrl)/v1/observations/$escaped" `
            -Credential $script:readCredential
        Assert-MatrixHttp $response 200 'Provider observation status'
        if ([long]$response.Json.metrics.capturesSucceeded -ge $MinimumCaptures) {
            return $response.Json
        }
        if ([string]$response.Json.state -notin @('starting', 'running')) {
            throw 'A provider observation became terminal before its bounded refresh capture.'
        }
        Start-Sleep -Milliseconds 100
    }
    throw 'A provider observation did not complete its bounded refresh capture in time.'
}

function Invoke-MatrixObservation {
    param([Parameter(Mandatory)] $Window)

    $sessionId = $null
    $stopped = $false
    try {
        $body = [ordered]@{
            nativeWindowHandle = [long]$Window.nativeWindowHandle
            debounceMs = 100
            captureTimeoutMs = 10000
            journalCapacity = 32
            snapshotCapacity = 4
            signalCapacity = 32
            maxConsecutiveFailures = 3
            schemaVersion = '1.1'
        }
        $start = Invoke-MatrixHttp `
            -Method POST `
            -Uri "$($script:baseUrl)/v1/observations" `
            -Credential $script:readCredential `
            -Body $body `
            -TimeoutSeconds 30
        Assert-MatrixHttp $start 201 'Scoped provider observation start'
        $sessionId = [string]$start.Json.sessionId
        Assert-MatrixCondition `
            -Condition (-not [string]::IsNullOrWhiteSpace($sessionId)) `
            -Message 'A provider observation did not return a session reference.'
        $activeProviderHealth = Get-PrivacySafeProviderHealth `
            -Operation 'Provider health during observation'
        Assert-MatrixCondition `
            -Condition ($activeProviderHealth.state -eq 'ready' -and
                $activeProviderHealth.generation -gt 0 -and
                $activeProviderHealth.activeObservations -eq 1 -and
                $activeProviderHealth.packageIdentityVerified) `
            -Message 'Provider health did not reflect the active isolated observation.'
        $baseline = [long]$start.Json.metrics.capturesSucceeded
        $escaped = [Uri]::EscapeDataString($sessionId)
        $refresh = Invoke-MatrixHttp `
            -Method POST `
            -Uri "$($script:baseUrl)/v1/observations/$escaped/refresh" `
            -Credential $script:readCredential
        Assert-MatrixHttp $refresh 202 'Provider observation refresh'
        $status = Wait-MatrixObservation `
            -SessionId $sessionId `
            -MinimumCaptures ($baseline + 1)
        $eventsResponse = Invoke-MatrixHttp `
            -Method GET `
            -Uri "$($script:baseUrl)/v1/observations/$escaped/events?after=0&limit=200" `
            -Credential $script:readCredential
        Assert-MatrixHttp $eventsResponse 200 'Provider observation event page'
        $events = @($eventsResponse.Json.events)
        Assert-MatrixCondition `
            -Condition ($events.Count -gt 0) `
            -Message 'A provider observation produced no lifecycle or capture events.'
        $stop = Invoke-MatrixHttp `
            -Method DELETE `
            -Uri "$($script:baseUrl)/v1/observations/$escaped" `
            -Credential $script:readCredential
        Assert-MatrixHttp $stop 200 'Provider observation stop'
        Assert-MatrixCondition `
            -Condition ([string]$stop.Json.state -eq 'stopped') `
            -Message 'A provider observation did not close in the stopped state.'
        $stopped = $true
        $settledProviderHealth = Get-PrivacySafeProviderHealth `
            -Operation 'Provider health after observation stop'
        Assert-MatrixCondition `
            -Condition ($settledProviderHealth.state -eq 'ready' -and
                $settledProviderHealth.generation -eq
                    $activeProviderHealth.generation -and
                $settledProviderHealth.activeObservations -eq 0 -and
                $settledProviderHealth.packageIdentityVerified) `
            -Message 'Provider health did not settle after the isolated observation stopped.'

        $eventKinds = @($events | ForEach-Object {
            $kind = [string]$_.kind
            if ($kind -match '^[A-Za-z][A-Za-z0-9]{0,63}$') {
                $kind
            } else {
                'other'
            }
        } | Sort-Object -Unique)
        return [ordered]@{
            captureAttempts = [long]$status.metrics.capturesAttempted
            capturesSucceeded = [long]$status.metrics.capturesSucceeded
            capturesFailed = [long]$status.metrics.capturesFailed
            capturesTimedOut = [long]$status.metrics.capturesTimedOut
            signalsReceived = [long]$status.metrics.signalsReceived
            signalsCoalesced = [long]$status.metrics.signalsCoalesced
            signalsDropped = [long]$status.metrics.signalsDropped
            averageCaptureDurationMs = if ($null -eq $status.metrics.averageCaptureDurationMs) {
                $null
            } else {
                [Math]::Round([double]$status.metrics.averageCaptureDurationMs, 2)
            }
            eventCount = $events.Count
            eventKinds = $eventKinds
            cursorGap = [bool]$eventsResponse.Json.cursorGap
            lastSnapshotTruncated = [bool]$status.metrics.lastSnapshotTruncated
            terminalErrorCode = if ($null -eq $status.terminalErrorCode) {
                $null
            } else {
                $candidate = [string]$status.terminalErrorCode
                Assert-MatrixCondition `
                    -Condition ($candidate -match '^[A-Z][A-Z0-9_]{0,95}$') `
                    -Message 'A provider observation returned a non-generic terminal code.'
                $candidate
            }
            providerHealth = [ordered]@{
                state = $settledProviderHealth.state
                generation = $settledProviderHealth.generation
                activeRequests = $settledProviderHealth.activeRequests
                activeObservationsWhileOpen =
                    $activeProviderHealth.activeObservations
                activeObservationsAfterStop =
                    $settledProviderHealth.activeObservations
                restartCount = $settledProviderHealth.restartCount
                restartBudgetRemaining =
                    $settledProviderHealth.restartBudgetRemaining
                lastFailureCode = $settledProviderHealth.lastFailureCode
                packageIdentityVerified =
                    $settledProviderHealth.packageIdentityVerified
            }
            closeState = 'stopped'
        }
    } finally {
        if (-not $stopped -and -not [string]::IsNullOrWhiteSpace($sessionId)) {
            try {
                $escaped = [Uri]::EscapeDataString($sessionId)
                $null = Invoke-MatrixHttp `
                    -Method DELETE `
                    -Uri "$($script:baseUrl)/v1/observations/$escaped" `
                    -Credential $script:readCredential
            } catch {
                $null = $_
            }
        }
    }
}

function Get-DuplicateSemanticCount {
    param([Parameter(Mandatory)][object[]] $Elements)

    $hashes = foreach ($element in $Elements) {
        $signature = '{0}|{1}|{2}|{3}' -f
            [string]$element.role,
            [string]$element.automationId,
            [string]$element.className,
            [string]$element.name
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($signature)
        [Convert]::ToHexString(
            [System.Security.Cryptography.SHA256]::HashData($bytes))
    }
    $duplicates = 0
    foreach ($group in @($hashes | Group-Object)) {
        if ($group.Count -gt 1) {
            $duplicates += $group.Count - 1
        }
    }
    return $duplicates
}

function Get-StableElementCount {
    param(
        [Parameter(Mandatory)][object[]] $First,
        [Parameter(Mandatory)][object[]] $Second
    )

    $ids = [System.Collections.Generic.HashSet[string]]::new(
        [System.StringComparer]::Ordinal)
    foreach ($element in $First) {
        $null = $ids.Add([string]$element.id)
    }
    $stable = 0
    foreach ($element in $Second) {
        if ($ids.Contains([string]$element.id)) {
            $stable++
        }
    }
    return $stable
}

function Get-PrivacySafeFrameworks {
    param([Parameter(Mandatory)][object[]] $Elements)

    $values = foreach ($element in $Elements) {
        $value = [string]$element.frameworkId
        if ([string]::IsNullOrWhiteSpace($value)) {
            'unknown'
        } elseif ($value -match '^[A-Za-z0-9._-]{1,64}$') {
            $value
        } else {
            'other'
        }
    }
    return @($values | Sort-Object -Unique | Select-Object -First 12)
}

function Invoke-MatrixRow {
    param(
        [Parameter(Mandatory)] $Row,
        [Parameter(Mandatory)] $Resolution
    )

    $window = $Resolution.Window
    $initialTitle = [string]$window.title
    $stableWindow = $null
    for ($stabilityAttempt = 0;
        $stabilityAttempt -lt 10 -and $null -eq $stableWindow;
        $stabilityAttempt++) {
        $before = @(Get-OwnerWindows | Where-Object {
            $candidateProcessName = [string]$_.processName
            [string]::Equals(
                [string]$_.title,
                $initialTitle,
                [System.StringComparison]::Ordinal) -or
            @($Row.ProcessNames | Where-Object {
                [string]::Equals(
                    $_,
                    $candidateProcessName,
                    [System.StringComparison]::OrdinalIgnoreCase)
            }).Count -gt 0
        })
        Start-Sleep -Milliseconds 500
        $after = @(Get-OwnerWindows | Where-Object {
            $candidateProcessName = [string]$_.processName
            [string]::Equals(
                [string]$_.title,
                $initialTitle,
                [System.StringComparison]::Ordinal) -or
            @($Row.ProcessNames | Where-Object {
                [string]::Equals(
                    $_,
                    $candidateProcessName,
                    [System.StringComparison]::OrdinalIgnoreCase)
            }).Count -gt 0
        })
        foreach ($candidate in $after) {
            if (@($before | Where-Object {
                [long]$_.nativeWindowHandle -eq
                    [long]$candidate.nativeWindowHandle
            }).Count -eq 1) {
                $stableWindow = $candidate
                break
            }
        }
    }
    Assert-MatrixCondition `
        -Condition ($null -ne $stableWindow) `
        -Message "The $($Row.Key) row did not retain one stable native window handle."
    $preferred = @($stableWindow | Where-Object {
        [long]$_.nativeWindowHandle -eq [long]$window.nativeWindowHandle
    })
    if ($preferred.Count -eq 1) {
        $window = $preferred[0]
    } else {
        $window = $stableWindow
    }
    $Resolution.Window = $window
    $null = $script:allowedProcessNames.Add([string]$window.processName)
    Assert-MatrixCondition `
        -Condition (-not [string]::IsNullOrWhiteSpace([string]$window.processName) -and
            -not [string]::IsNullOrWhiteSpace([string]$window.title) -and
            [long]$window.nativeWindowHandle -gt 0) `
        -Message "The $($Row.Key) row lacked exact scope metadata."
    Add-ExactReadGrant $window
    Assert-ScopedWindowDisclosure -Window $window

    $firstCapture = Invoke-WindowCapture $window
    $secondCapture = Invoke-WindowCapture $window
    $first = $firstCapture.Snapshot
    $second = $secondCapture.Snapshot
    $elements = @($first.elements)
    $secondElements = @($second.elements)
    Assert-MatrixCondition `
        -Condition ($elements.Count -gt 0) `
        -Message "The $($Row.Key) provider returned an empty semantic snapshot."
    Assert-MatrixCondition `
        -Condition (@($elements | Where-Object {
            $_.state.password -eq $true -and $null -ne $_.value
        }).Count -eq 0) `
        -Message "The $($Row.Key) provider exposed a password value."

    $stable = Get-StableElementCount -First $elements -Second $secondElements
    $focusedState = @($elements | Where-Object { $_.state.focused -eq $true })
    $focusResolved = -not [string]::IsNullOrWhiteSpace([string]$first.focusedElementId) -and
        @($elements | Where-Object id -eq $first.focusedElementId).Count -eq 1
    $namedCount = @($elements | Where-Object {
        -not [string]::IsNullOrWhiteSpace([string]$_.name)
    }).Count
    $actionableCount = @($elements | Where-Object {
        @($_.supportedActions).Count -gt 0
    }).Count
    $statefulCount = @($elements | Where-Object {
        $null -ne $_.state.selected -or
        $null -ne $_.state.toggleState -or
        $null -ne $_.state.expandCollapseState -or
        $null -ne $_.state.rangeValue -or
        $null -ne $_.state.horizontalScrollPercent -or
        $null -ne $_.state.verticalScrollPercent
    }).Count
    $observation = Invoke-MatrixObservation $window
    Assert-MatrixCondition `
        -Condition ($observation.capturesFailed -eq 0 -and
            $observation.capturesTimedOut -eq 0) `
        -Message "The $($Row.Key) observation recorded a provider failure or timeout."

    return [ordered]@{
        row = $Row.Key
        reusedExistingWindow = [bool]$Resolution.Reused
        frameworks = Get-PrivacySafeFrameworks $elements
        elementCount = $elements.Count
        namedElementCount = $namedCount
        unnamedElementCount = $elements.Count - $namedCount
        duplicateSemanticCount = Get-DuplicateSemanticCount $elements
        distinctRoleCount = @($elements.role | Sort-Object -Unique).Count
        actionableElementCount = $actionableCount
        statefulElementCount = $statefulCount
        passwordElementCount = @($elements | Where-Object { $_.state.password -eq $true }).Count
        firstCaptureDurationMs = $firstCapture.DurationMs
        secondCaptureDurationMs = $secondCapture.DurationMs
        stableElementCount = $stable
        stableElementPercent = [Math]::Round(
            (100.0 * $stable / [Math]::Max(1, $elements.Count)),
            2)
        focusedElementResolved = [bool]$focusResolved
        focusedStateCount = $focusedState.Count
        truncated = [bool]$first.truncated
        observation = $observation
        passed = $true
    }
}

function Test-DurableAuditRedaction {
    $auditFiles = @(
        Get-ChildItem `
            -LiteralPath (Split-Path -Parent $script:auditPath) `
            -File | Where-Object Name -Like 'provider-matrix.jsonl*')
    Assert-MatrixCondition `
        -Condition ($auditFiles.Count -gt 0) `
        -Message 'The provider matrix produced no durable audit evidence.'
    $text = ($auditFiles | ForEach-Object {
        [System.IO.File]::ReadAllText($_.FullName)
    }) -join [Environment]::NewLine
    foreach ($secret in @(
        [string]$script:ownerCredential.secret,
        [string]$script:readCredential.secret)) {
        Assert-MatrixCondition `
            -Condition (-not $text.Contains(
                $secret,
                [System.StringComparison]::Ordinal)) `
            -Message 'A matrix credential entered durable audit.'
    }
    $allowedFields = @(
        'sequence',
        'occurredAtUtc',
        'clientId',
        'operation',
        'capability',
        'outcome',
        'reasonCode',
        'processName',
        'targetHash',
        'action',
        'risk',
        'errorCode',
        'durationMs',
        'idempotencyKeyHash',
        'schemaVersion',
        'auditStreamId')
    $knownOperations = @(
        'actions.execute',
        'authorization.approvals.decide',
        'authorization.approvals.get',
        'authorization.approvals.list',
        'authorization.audit.read',
        'authorization.clients.create',
        'authorization.clients.disable',
        'authorization.clients.list',
        'authorization.clients.rotate-secret',
        'authorization.grants.create',
        'authorization.grants.delete',
        'authorization.grants.list',
        'authentication.request',
        'observations.start',
        'observations.stop',
        'snapshots.capture',
        'snapshots.capture.match',
        'windows.list',
        'operation.unknown')
    $knownCapabilities = @(
        'none',
        'windowsRead',
        'snapshotCapture',
        'snapshotRead',
        'elementSearch',
        'observationManage',
        'actionPreview',
        'actionExecute',
        'approvalRead',
        'approvalDecide',
        'authorizationManage',
        'auditRead',
        'all')
    $knownOutcomes = @(
        'allowed',
        'denied',
        'approvalRequired',
        'approved',
        'rejected',
        'succeeded',
        'failed',
        'replayed',
        'rateLimited')
    $knownActions = @(
        'focus',
        'invoke',
        'setValue',
        'setRangeValue',
        'toggle',
        'select',
        'expand',
        'collapse',
        'scrollForward',
        'scrollBackward')
    $knownRisks = @('reversible', 'mutating', 'sensitive')
    foreach ($file in $auditFiles) {
        foreach ($line in [System.IO.File]::ReadAllLines($file.FullName)) {
            if ([string]::IsNullOrWhiteSpace($line)) {
                continue
            }
            foreach ($forbiddenMarker in @(
                'screenshot',
                'ocrText',
                'System.Windows.Automation',
                'AutomationElement',
                'ControlType.')) {
                Assert-MatrixCondition `
                    -Condition (-not $line.Contains(
                        $forbiddenMarker,
                        [System.StringComparison]::OrdinalIgnoreCase)) `
                    -Message 'Screenshot, OCR, or raw UIA object/type information entered durable audit.'
            }
            try {
                $record = $line | ConvertFrom-Json -Depth 20
            } catch {
                throw 'The provider-matrix durable audit contains malformed JSONL.'
            }
            $unexpected = @($record.PSObject.Properties.Name | Where-Object {
                $_ -notin $allowedFields
            })
            Assert-MatrixCondition `
                -Condition ($unexpected.Count -eq 0) `
                -Message 'The provider-matrix durable audit contains an unexpected field.'
            if (-not [string]::IsNullOrWhiteSpace([string]$record.processName)) {
                Assert-MatrixCondition `
                    -Condition $script:allowedProcessNames.Contains(
                        [string]$record.processName) `
                    -Message 'The provider-matrix durable audit contains an unexpected process identity.'
            }
            Assert-MatrixCondition `
                -Condition ([long]$record.sequence -gt 0 -and
                    [string]$record.clientId -match
                        '^(client_[0-9a-f]{32}|unknown|unknown:[0-9a-f]{24})$' -and
                    [string]$record.operation -in $knownOperations -and
                    [string]$record.capability -in $knownCapabilities -and
                    [string]$record.outcome -in $knownOutcomes -and
                    [string]$record.reasonCode -match '^[A-Z0-9_]{1,96}$' -and
                    ($null -eq $record.targetHash -or
                        [string]$record.targetHash -match '^[0-9a-f]{24}$') -and
                    ($null -eq $record.action -or
                        [string]$record.action -in $knownActions) -and
                    ($null -eq $record.risk -or
                        [string]$record.risk -in $knownRisks) -and
                    ($null -eq $record.errorCode -or
                        [string]$record.errorCode -match '^[A-Z0-9_]{1,96}$') -and
                    ($null -eq $record.durationMs -or
                        [double]$record.durationMs -ge 0 -and
                        [double]::IsFinite([double]$record.durationMs)) -and
                    ($null -eq $record.idempotencyKeyHash -or
                        [string]$record.idempotencyKeyHash -match '^[0-9a-f]{24}$') -and
                    [string]$record.schemaVersion -eq '1.0' -and
                    [string]$record.auditStreamId -match
                        '^(audit_[0-9a-f]{32}|audit_unknown)$') `
                -Message 'A durable audit field escaped its canonical redacted contract.'
        }
    }
}

Assert-MatrixCondition -Condition $IsWindows -Message 'The provider matrix requires Windows.'
$repoRoot = Split-Path -Parent $PSScriptRoot
$script:adminDll = Join-Path $repoRoot 'src/AgentAccess.Admin/bin/Release/net10.0/AgentAccess.Admin.dll'
$script:secureApiDll = Join-Path $repoRoot 'src/AgentAccess.SecureApi/bin/Release/net10.0-windows/AgentAccess.SecureApi.dll'
if (-not [string]::IsNullOrWhiteSpace($InstalledProductRoot)) {
    $productRoot = [IO.Path]::GetFullPath($InstalledProductRoot)
    $activePath = Join-Path $productRoot 'active.json'
    Assert-MatrixCondition `
        -Condition (Test-Path -LiteralPath $activePath -PathType Leaf) `
        -Message 'The installed active-version record is unavailable.'
    $active = Get-Content -LiteralPath $activePath -Raw |
        ConvertFrom-Json -AsHashtable -NoEnumerate
    Assert-MatrixCondition `
        -Condition ($active.schemaVersion -eq '1.0' -and
            $active.productId -eq 'AgentAccess' -and
            $active.activeVersion -match '^0\.(?:6|7)\.0-dev(?:\.[1-9][0-9]*)?$') `
        -Message 'The installed active-version record is outside supported private acceptance.'
    $versionRoot = Join-Path `
        $productRoot `
        "versions\$($active.activeVersion)"
    $script:adminDll = Join-Path `
        $versionRoot `
        'payload\admin\AgentAccess.Admin.dll'
    $script:secureApiDll = Join-Path `
        $versionRoot `
        'payload\secure-host\AgentAccess.SecureApi.dll'
}
$script:dotnetPath = (Get-Command dotnet -ErrorAction Stop).Source
foreach ($binary in @($script:adminDll, $script:secureApiDll)) {
    Assert-MatrixCondition `
        -Condition (Test-Path -LiteralPath $binary -PathType Leaf) `
        -Message 'A required Release binary is missing. Run the v0.4 quality gate first.'
}

$script:tempRoot = Join-Path `
    ([System.IO.Path]::GetTempPath()) `
    ('agentaccess-secure-provider-matrix-' + [Guid]::NewGuid().ToString('N'))
$script:storePath = Join-Path $script:tempRoot 'authorization.json'
$script:auditPath = Join-Path $script:tempRoot 'audit/provider-matrix.jsonl'
Assert-MatrixCondition `
    -Condition ([System.IO.Path]::GetExtension($script:storePath) -eq '.json' -and
        [System.IO.Path]::GetExtension($script:auditPath) -eq '.jsonl' -and
        -not [string]::Equals(
            [System.IO.Path]::GetFullPath($script:storePath),
            [System.IO.Path]::GetFullPath($script:auditPath),
            [System.StringComparison]::OrdinalIgnoreCase)) `
    -Message 'Authorization store and durable audit paths must be distinct .json and .jsonl files.'
$port = Get-FreeLoopbackPort
$script:baseUrl = "http://127.0.0.1:$port"
$script:httpClient = [System.Net.Http.HttpClient]::new()
$script:httpClient.Timeout = [TimeSpan]::FromSeconds(35)
$script:secureApi = $null
$script:ownerCredential = $null
$script:readCredential = $null
$script:allowedHandles = [System.Collections.Generic.HashSet[long]]::new()
$script:allowedProcessNames = [System.Collections.Generic.HashSet[string]]::new(
    [System.StringComparer]::OrdinalIgnoreCase)
$script:ownedProcessIds = @{}
$script:safetyRetainedProcessCount = 0
$script:launcherProcesses = [System.Collections.Generic.List[object]]::new()
$rows = @(
    [pscustomobject]@{
        Key = 'Notepad'
        ProcessNames = @('Notepad')
        CleanupAllowed = $true
    },
    [pscustomobject]@{
        Key = 'FileExplorer'
        ProcessNames = @('explorer')
        CleanupAllowed = $false
    },
    [pscustomobject]@{
        Key = 'Settings'
        ProcessNames = @('SystemSettings')
        CleanupAllowed = $false
    },
    [pscustomobject]@{
        Key = 'MicrosoftEdge'
        ProcessNames = @('msedge')
        CleanupAllowed = $false
    },
    [pscustomobject]@{
        Key = 'VisualStudioCode'
        ProcessNames = @('Code')
        CleanupAllowed = $true
    },
    [pscustomobject]@{
        Key = 'GitHubDesktop'
        ProcessNames = @('GitHubDesktop')
        CleanupAllowed = $true
    },
    [pscustomobject]@{
        Key = 'Calculator'
        ProcessNames = @('CalculatorApp', 'Calculator', 'ApplicationFrameHost')
        CleanupAllowed = $true
    })

$matrixResults = [System.Collections.Generic.List[object]]::new()
$finalResult = $null
try {
    $null = New-Item -ItemType Directory -Path $script:tempRoot
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $script:auditPath)
    $script:ownerCredential = Invoke-AdminCommand -Command 'bootstrap' -Arguments @(
        '--name', 'Provider matrix owner',
        '--store', $script:storePath,
        '--rpm', '1000',
        '--concurrency', '16')
    $script:readCredential = Invoke-AdminCommand -Command 'client-create' -Arguments @(
        '--name', 'Provider matrix read-only client',
        '--store', $script:storePath,
        '--rpm', '1000',
        '--concurrency', '8')
    Assert-MatrixCondition `
        -Condition (-not [string]::IsNullOrWhiteSpace(
            [string]$script:ownerCredential.secret) -and
            -not [string]::IsNullOrWhiteSpace(
                [string]$script:readCredential.secret)) `
        -Message 'Local bootstrap did not issue the required one-time credentials.'

    Start-MatrixSecureApi
    $root = Invoke-MatrixHttp -Method GET -Uri "$($script:baseUrl)/"
    Assert-MatrixHttp $root 200 'Secure provider-matrix root'
    Assert-MatrixCondition `
        -Condition ($root.Json.actionsEnabled -eq $false -and
            $root.Json.contract.remoteBindingSupported -eq $false) `
        -Message 'The Secure API did not preserve read-only loopback-only matrix invariants.'
    $initialProviderHealth = Get-PrivacySafeProviderHealth `
        -Operation 'Initial provider health'
    Assert-MatrixCondition `
        -Condition ($initialProviderHealth.state -eq 'stopped' -and
            $initialProviderHealth.generation -eq 0 -and
            $initialProviderHealth.activeRequests -eq 0 -and
            $initialProviderHealth.activeObservations -eq 0 -and
            -not $initialProviderHealth.packageIdentityVerified) `
        -Message 'The provider was not in its expected unused initial state.'

    foreach ($row in $rows) {
        $resolution = Resolve-MatrixWindow $row
        Register-OwnedApplicationProcesses -Row $row -Resolution $resolution
        $rowResult = $null
        $lastFailure = $null
        for ($attempt = 0; $attempt -lt 2 -and $null -eq $rowResult; $attempt++) {
            try {
                $rowResult = Invoke-MatrixRow `
                    -Row $row `
                    -Resolution $resolution
            } catch {
                $lastFailure = $_.Exception.Message
                if ($attempt -eq 0) {
                    $fresh = @(Get-MatchingWindows $row)
                    if ($fresh.Count -gt 0) {
                        $sameHandle = @($fresh | Where-Object {
                            [long]$_.nativeWindowHandle -eq
                                [long]$resolution.Window.nativeWindowHandle
                        })
                        $resolution.Window = if ($sameHandle.Count -gt 0) {
                            $sameHandle[0]
                        } else {
                            $fresh[0]
                        }
                    }
                }
            }
        }
        Assert-MatrixCondition `
            -Condition ($null -ne $rowResult) `
            -Message "Required provider-matrix row $($row.Key) failed: $lastFailure"
        $matrixResults.Add($rowResult)
    }

    Assert-MatrixCondition `
        -Condition ($matrixResults.Count -eq $rows.Count -and
            @($matrixResults | Where-Object { -not $_.passed }).Count -eq 0) `
        -Message 'One or more required provider-matrix rows were not validated.'
    $finalProviderHealth = Get-PrivacySafeProviderHealth `
        -Operation 'Final provider health'
    Assert-MatrixCondition `
        -Condition ($finalProviderHealth.state -eq 'ready' -and
            $finalProviderHealth.generation -gt 0 -and
            $finalProviderHealth.activeRequests -eq 0 -and
            $finalProviderHealth.activeObservations -eq 0 -and
            $finalProviderHealth.packageIdentityVerified) `
        -Message 'The provider did not finish the matrix in a healthy settled state.'
    Stop-MatrixSecureApi
    Test-DurableAuditRedaction

    $finalResult = [ordered]@{
        schemaVersion = '1.1'
        status = 'passed'
        transport = 'authenticated-loopback'
        actionsEnabled = $false
        scopeDimensions = @('process', 'handle')
        requiredRowCount = $rows.Count
        passedRowCount = $matrixResults.Count
        providerHealth = [ordered]@{
            initial = $initialProviderHealth
            final = $finalProviderHealth
        }
        rows = $matrixResults.ToArray()
        aggregate = [ordered]@{
            totalElements = [long](
                $matrixResults |
                    ForEach-Object { [long]$_['elementCount'] } |
                    Measure-Object -Sum).Sum
            totalUnnamedElements = [long](
                $matrixResults |
                    ForEach-Object { [long]$_['unnamedElementCount'] } |
                    Measure-Object -Sum).Sum
            totalDuplicateSemantics = [long](
                $matrixResults |
                    ForEach-Object { [long]$_['duplicateSemanticCount'] } |
                    Measure-Object -Sum).Sum
            totalObservationEvents = [long](
                $matrixResults |
                    ForEach-Object { [long]$_['observation']['eventCount'] } |
                    Measure-Object -Sum).Sum
            totalProviderFailures = [long](
                $matrixResults |
                    ForEach-Object { [long]$_['observation']['capturesFailed'] } |
                    Measure-Object -Sum).Sum
            totalProviderTimeouts = [long](
                $matrixResults |
                    ForEach-Object { [long]$_['observation']['capturesTimedOut'] } |
                    Measure-Object -Sum).Sum
            truncatedRowCount = @($matrixResults | Where-Object {
                [bool]$_['truncated']
            }).Count
            focusedRowCount = @(
                $matrixResults | Where-Object {
                    [bool]$_['focusedElementResolved']
                }).Count
            reusedWindowCount = @(
                $matrixResults | Where-Object {
                    [bool]$_['reusedExistingWindow']
                }).Count
            exactOwnedProcessCleanupCount = $script:ownedProcessIds.Count
            safetyRetainedProcessCount = $script:safetyRetainedProcessCount
            nonOwnedApplicationClassesLeftOpen = @(
                $rows | Where-Object { -not $_.CleanupAllowed }).Count
        }
        durableAuditRedaction = $true
        credentialsPrinted = $false
        titlesPrinted = $false
        controlNamesPrinted = $false
        snapshotsPrinted = $false
    }
} finally {
    try { Stop-MatrixSecureApi } catch { $null = $_ }
    try { Stop-OwnedMatrixApplications } catch { $null = $_ }
    foreach ($launcher in @($script:launcherProcesses)) {
        try { $launcher.Dispose() } catch { $null = $_ }
    }
    $script:httpClient.Dispose()
    if (Test-Path -LiteralPath $script:tempRoot) {
        $resolved = [System.IO.Path]::GetFullPath($script:tempRoot)
        $temp = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
        if ($resolved.StartsWith(
            $temp,
            [System.StringComparison]::OrdinalIgnoreCase) -and
            [System.IO.Path]::GetFileName($resolved).StartsWith(
                'agentaccess-secure-provider-matrix-',
                [System.StringComparison]::Ordinal)) {
            $removed = $false
            for ($attempt = 0; $attempt -lt 20 -and -not $removed; $attempt++) {
                try {
                    Remove-Item -LiteralPath $resolved -Recurse -Force
                    $removed = $true
                } catch [System.IO.IOException] {
                    if ($attempt -eq 19) {
                        throw
                    }
                    [System.GC]::Collect()
                    [System.GC]::WaitForPendingFinalizers()
                    Start-Sleep -Milliseconds 100
                }
            }
        }
    }
}

Write-Output ($finalResult | ConvertTo-Json -Depth 30 -Compress)
