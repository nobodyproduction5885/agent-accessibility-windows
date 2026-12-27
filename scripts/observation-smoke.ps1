[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [long]$Handle,

    [string]$BaseUrl = 'http://127.0.0.1:8765'
)

$ErrorActionPreference = 'Stop'

function Start-ObservationGet {
    param(
        [Parameter(Mandatory)]
        [System.Net.Http.HttpClient]$Client,

        [Parameter(Mandatory)]
        [string]$Uri,

        [hashtable]$Headers = @{},

        [System.Threading.CancellationToken]$CancellationToken =
            [System.Threading.CancellationToken]::None
    )

    $request = [System.Net.Http.HttpRequestMessage]::new(
        [System.Net.Http.HttpMethod]::Get,
        [Uri]$Uri)
    try {
        foreach ($name in $Headers.Keys) {
            foreach ($value in @($Headers[$name])) {
                if (-not $request.Headers.TryAddWithoutValidation(
                        [string]$name,
                        [string]$value)) {
                    throw "Unable to add request header '$name'."
                }
            }
        }

        $responseTask = $Client.SendAsync(
            $request,
            [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead,
            $CancellationToken)
        return [pscustomobject]@{
            Request = $request
            ResponseTask = $responseTask
        }
    }
    catch {
        $request.Dispose()
        throw
    }
}

function Assert-ObservationProblem {
    param(
        [Parameter(Mandatory)]
        [System.Net.Http.HttpClient]$Client,

        [Parameter(Mandatory)]
        [string]$Uri,

        [Parameter(Mandatory)]
        [int]$ExpectedStatus,

        [Parameter(Mandatory)]
        [string]$ExpectedErrorCode,

        [hashtable]$Headers = @{}
    )

    $operation = $null
    $response = $null
    try {
        $operation = Start-ObservationGet -Client $Client -Uri $Uri -Headers $Headers
        $response = $operation.ResponseTask.GetAwaiter().GetResult()
        $actualStatus = [int]$response.StatusCode
        if ($actualStatus -ne $ExpectedStatus) {
            throw "Expected HTTP $ExpectedStatus for '$Uri', but received HTTP $actualStatus."
        }

        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $errorCodePattern = '"errorCode"\s*:\s*"' +
            [regex]::Escape($ExpectedErrorCode) + '"'
        if ($body -notmatch $errorCodePattern) {
            throw "Expected error code '$ExpectedErrorCode' for '$Uri'."
        }
    }
    finally {
        if ($null -ne $response) {
            $response.Dispose()
        }

        if ($null -ne $operation) {
            $operation.Request.Dispose()
        }
    }
}

function Wait-ForObservationCaptures {
    param(
        [Parameter(Mandatory)]
        [string]$SessionUri,

        [Parameter(Mandatory)]
        [long]$MinimumCaptures,

        [ValidateRange(1, 60)]
        [int]$TimeoutSeconds = 10
    )

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $status = Invoke-RestMethod -Uri $SessionUri
        if ([long]$status.metrics.capturesSucceeded -ge $MinimumCaptures) {
            return $status
        }

        if ($status.state -notin @('starting', 'running')) {
            throw "Observation became terminal before $MinimumCaptures captures: '$($status.state)'."
        }

        Start-Sleep -Milliseconds 100
    } while ([DateTimeOffset]::UtcNow -lt $deadline)

    throw "Observation did not reach $MinimumCaptures successful captures within $TimeoutSeconds seconds."
}

function Read-ObservationSseLine {
    param(
        [Parameter(Mandatory)]
        [System.IO.StreamReader]$Reader,

        [Parameter(Mandatory)]
        [System.Threading.CancellationToken]$CancellationToken,

        [Parameter(Mandatory)]
        [string]$Description
    )

    try {
        return $Reader.ReadLineAsync($CancellationToken).AsTask().GetAwaiter().GetResult()
    }
    catch [System.OperationCanceledException] {
        throw "$Description did not produce a complete SSE line before its timeout."
    }
}

function Read-ObservationSse {
    param(
        [Parameter(Mandatory)]
        [pscustomobject]$Operation,

        [Parameter(Mandatory)]
        [System.Threading.CancellationTokenSource]$CancellationSource,

        [Parameter(Mandatory)]
        [string]$Description,

        [ValidateRange(1, 200)]
        [int]$MaximumDataEvents = 1,

        [switch]$StopAfterHeartbeat,

        [switch]$ReadToEnd
    )

    $response = $null
    $stream = $null
    $reader = $null
    $reachedEnd = $false
    $frames = [System.Collections.Generic.List[object]]::new()
    $dataEvents = [System.Collections.Generic.List[object]]::new()
    $heartbeatCount = 0
    $currentId = $null
    $currentEvent = $null
    $currentData = [System.Collections.Generic.List[string]]::new()

    try {
        try {
            $responseTask = $Operation.ResponseTask.WaitAsync($CancellationSource.Token)
            $response = $responseTask.GetAwaiter().GetResult()
        }
        catch [System.OperationCanceledException] {
            throw "$Description did not establish before its timeout."
        }

        if ([int]$response.StatusCode -ne 200) {
            throw "$Description returned HTTP $([int]$response.StatusCode) instead of HTTP 200."
        }

        $contentType = [string]$response.Content.Headers.ContentType
        $noStore = $null -ne $response.Headers.CacheControl -and
            $response.Headers.CacheControl.NoStore
        $stream = $response.Content.ReadAsStream()
        $reader = [System.IO.StreamReader]::new($stream)

        while ($true) {
            $line = Read-ObservationSseLine `
                -Reader $reader `
                -CancellationToken $CancellationSource.Token `
                -Description $Description
            if ($null -eq $line) {
                $reachedEnd = $true
                break
            }

            if ($line.Length -eq 0) {
                if ($null -ne $currentId -or $null -ne $currentEvent -or $currentData.Count -gt 0) {
                    $dataText = $currentData -join "`n"
                    $sequence = $null
                    if (-not [string]::IsNullOrWhiteSpace($currentId)) {
                        if ($currentId -notmatch '^[0-9]+$') {
                            throw "$Description returned a non-decimal SSE event ID."
                        }

                        if ([string]::IsNullOrWhiteSpace($currentEvent)) {
                            throw "$Description returned an SSE event ID without an event type."
                        }

                        if ([string]::IsNullOrWhiteSpace($dataText)) {
                            throw "$Description returned an SSE event ID without JSON data."
                        }

                        try {
                            $payload = $dataText | ConvertFrom-Json -Depth 20
                        }
                        catch {
                            throw "$Description returned an SSE event with invalid JSON data."
                        }

                        $sequence = [long]$currentId
                        if ([long]$payload.sequence -ne $sequence) {
                            throw "$Description returned an SSE ID that does not match its event sequence."
                        }
                    }
                    elseif ($currentEvent -ne 'cursor-gap') {
                        throw "$Description returned an SSE frame without an event ID."
                    }

                    $frame = [pscustomobject]@{
                        Event = $currentEvent
                        Id = $currentId
                        Sequence = $sequence
                    }
                    $frames.Add($frame)
                    if ($null -ne $sequence) {
                        $dataEvents.Add($frame)
                    }

                    $currentId = $null
                    $currentEvent = $null
                    $currentData = [System.Collections.Generic.List[string]]::new()
                    if (-not $ReadToEnd -and $dataEvents.Count -ge $MaximumDataEvents) {
                        break
                    }
                }

                continue
            }

            if ($line.StartsWith(':')) {
                if ($line -eq ': heartbeat') {
                    $heartbeatCount++
                    if ($StopAfterHeartbeat) {
                        break
                    }
                }

                continue
            }

            if ($line.StartsWith('id:')) {
                $currentId = $line.Substring(3).Trim()
                continue
            }

            if ($line.StartsWith('event:')) {
                $currentEvent = $line.Substring(6).Trim()
                continue
            }

            if ($line.StartsWith('data:')) {
                $currentData.Add($line.Substring(5).TrimStart())
                continue
            }

            throw "$Description returned an unsupported SSE line."
        }

        return [pscustomobject]@{
            ContentType = $contentType
            NoStore = [bool]$noStore
            Frames = $frames.ToArray()
            DataEvents = $dataEvents.ToArray()
            HeartbeatCount = $heartbeatCount
            ReachedEnd = $reachedEnd
        }
    }
    finally {
        if (-not $reachedEnd -and -not $CancellationSource.IsCancellationRequested) {
            $CancellationSource.Cancel()
        }

        if ($null -ne $reader) {
            $reader.Dispose()
        }
        elseif ($null -ne $stream) {
            $stream.Dispose()
        }

        if ($null -ne $response) {
            $response.Dispose()
        }

        $Operation.Request.Dispose()
    }
}

function Invoke-ObservationSse {
    param(
        [Parameter(Mandatory)]
        [System.Net.Http.HttpClient]$Client,

        [Parameter(Mandatory)]
        [string]$Uri,

        [Parameter(Mandatory)]
        [string]$Description,

        [hashtable]$Headers = @{},

        [ValidateRange(1, 200)]
        [int]$MaximumDataEvents = 1,

        [ValidateRange(1, 60)]
        [int]$TimeoutSeconds = 25,

        [switch]$StopAfterHeartbeat,

        [switch]$ReadToEnd
    )

    $cancellation = [System.Threading.CancellationTokenSource]::new()
    try {
        $cancellation.CancelAfter([TimeSpan]::FromSeconds($TimeoutSeconds))
        $operation = Start-ObservationGet `
            -Client $Client `
            -Uri $Uri `
            -Headers $Headers `
            -CancellationToken $cancellation.Token
        return Read-ObservationSse `
            -Operation $operation `
            -CancellationSource $cancellation `
            -Description $Description `
            -MaximumDataEvents $MaximumDataEvents `
            -StopAfterHeartbeat:$StopAfterHeartbeat `
            -ReadToEnd:$ReadToEnd
    }
    finally {
        $cancellation.Dispose()
    }
}

function Assert-SseMetadata {
    param(
        [Parameter(Mandatory)]
        [pscustomobject]$Sse,

        [Parameter(Mandatory)]
        [string]$Description
    )

    if ($Sse.ContentType -notlike 'text/event-stream*') {
        throw "$Description did not return the SSE content type."
    }

    if (-not $Sse.NoStore) {
        throw "$Description did not return Cache-Control: no-store."
    }
}

function Assert-StrictlyIncreasingSequences {
    param(
        [Parameter(Mandatory)]
        [object[]]$Events,

        [Parameter(Mandatory)]
        [long]$AfterSequence,

        [Parameter(Mandatory)]
        [string]$Description
    )

    if ($Events.Count -eq 0) {
        throw "$Description did not contain any observation events."
    }

    $previous = $AfterSequence
    foreach ($observationEvent in $Events) {
        $sequence = [long]$observationEvent.sequence
        if ($sequence -le $previous) {
            throw "$Description contains a non-increasing sequence '$sequence' after '$previous'."
        }

        $previous = $sequence
    }
}

function Assert-StrictlyIncreasingSseSequences {
    param(
        [Parameter(Mandatory)]
        [object[]]$Events,

        [Parameter(Mandatory)]
        [long]$AfterSequence,

        [Parameter(Mandatory)]
        [string]$Description
    )

    if ($Events.Count -eq 0) {
        throw "$Description did not contain any SSE data events."
    }

    $previous = $AfterSequence
    foreach ($observationEvent in $Events) {
        $sequence = [long]$observationEvent.Sequence
        if ($sequence -le $previous) {
            throw "$Description contains a non-increasing SSE sequence '$sequence' after '$previous'."
        }

        $previous = $sequence
    }
}

if ($Handle -le 0) {
    throw '-Handle must be a positive native window handle.'
}

try {
    $baseUri = [Uri]$BaseUrl
}
catch {
    throw '-BaseUrl must be an absolute HTTP(S) URL.'
}

if (-not $baseUri.IsAbsoluteUri -or $baseUri.Scheme -notin @('http', 'https')) {
    throw '-BaseUrl must be an absolute HTTP(S) URL.'
}

$base = $BaseUrl.TrimEnd('/')
$health = Invoke-RestMethod -Uri "$base/v1/health"
if ($health.status -ne 'ok') {
    throw 'AgentAccess API health endpoint did not return ok.'
}

if ($health.actionsEnabled) {
    throw 'Observation smoke is read-only; start AgentAccess.Api with actions disabled.'
}

$startBody = @{
    schemaVersion = '1.1'
    nativeWindowHandle = $Handle
    debounceMs = 25
    captureTimeoutMs = 5000
    journalCapacity = 32
    snapshotCapacity = 8
    signalCapacity = 64
    maxConsecutiveFailures = 3
} | ConvertTo-Json -Compress

$httpClient = [System.Net.Http.HttpClient]::new()
$httpClient.Timeout = [TimeSpan]::FromSeconds(30)
$session = $null
$stopped = $false
try {
    $session = Invoke-RestMethod -Method Post `
        -Uri "$base/v1/observations" `
        -ContentType 'application/json' `
        -Body $startBody
    $sessionId = [string]$session.sessionId
    if ([string]::IsNullOrWhiteSpace($sessionId)) {
        throw 'Observation start did not return a session ID.'
    }

    $escapedSessionId = [Uri]::EscapeDataString($sessionId)
    $sessionUri = "$base/v1/observations/$escapedSessionId"
    $sessions = @(Invoke-RestMethod -Uri "$base/v1/observations")
    if (@($sessions | Where-Object { $_.sessionId -eq $sessionId }).Count -ne 1) {
        throw 'Observation list did not contain the newly started session exactly once.'
    }

    $status = Invoke-RestMethod -Uri $sessionUri
    if ([long]$status.nativeWindowHandle -ne $Handle) {
        throw 'Observation status did not retain the requested native window handle.'
    }

    $refresh = Invoke-RestMethod -Method Post -Uri "$sessionUri/refresh"
    if (-not $refresh.accepted) {
        throw 'Observation refresh was not accepted.'
    }

    $status = Wait-ForObservationCaptures -SessionUri $sessionUri -MinimumCaptures 2
    $firstPage = Invoke-RestMethod -Uri "$sessionUri/events?after=0&limit=1"
    $firstEvents = @($firstPage.events)
    Assert-StrictlyIncreasingSequences -Events $firstEvents -AfterSequence 0 -Description 'First event page'
    $firstNext = [long]$firstPage.nextAfterSequence
    if ($firstNext -ne [long]$firstEvents[-1].sequence) {
        throw 'First event page returned an incorrect nextAfterSequence cursor.'
    }

    $capturesBeforeSecondRefresh = [long]$status.metrics.capturesSucceeded
    $refresh = Invoke-RestMethod -Method Post -Uri "$sessionUri/refresh"
    if (-not $refresh.accepted) {
        throw 'Second observation refresh was not accepted.'
    }

    $status = Wait-ForObservationCaptures `
        -SessionUri $sessionUri `
        -MinimumCaptures ($capturesBeforeSecondRefresh + 1)
    $resumedPage = Invoke-RestMethod -Uri "$sessionUri/events?after=$firstNext&limit=200"
    $resumedEvents = @($resumedPage.events)
    Assert-StrictlyIncreasingSequences `
        -Events $resumedEvents `
        -AfterSequence $firstNext `
        -Description 'Resumed event page'
    $resumedNext = [long]$resumedPage.nextAfterSequence
    if ($resumedNext -ne [long]$resumedEvents[-1].sequence) {
        throw 'Resumed event page returned an incorrect nextAfterSequence cursor.'
    }

    $invalidCursorQueries = @(
        [pscustomobject]@{ Name = 'malformed'; Query = 'after=not-a-number' },
        [pscustomobject]@{ Name = 'repeated'; Query = 'after=0&after=1' },
        [pscustomobject]@{ Name = 'blank'; Query = 'after=' },
        [pscustomobject]@{ Name = 'negative'; Query = 'after=-1' },
        [pscustomobject]@{ Name = 'overflow'; Query = 'after=9223372036854775808' },
        [pscustomobject]@{ Name = 'fractional'; Query = 'after=1.0' }
    )
    foreach ($invalidCursor in $invalidCursorQueries) {
        Assert-ObservationProblem `
            -Client $httpClient `
            -Uri "$sessionUri/events?$($invalidCursor.Query)" `
            -ExpectedStatus 400 `
            -ExpectedErrorCode 'INVALID_EVENT_CURSOR'
        Assert-ObservationProblem `
            -Client $httpClient `
            -Uri "$sessionUri/stream?$($invalidCursor.Query)" `
            -ExpectedStatus 400 `
            -ExpectedErrorCode 'INVALID_EVENT_CURSOR'
    }

    $invalidLastEventIds = @(
        [pscustomobject]@{ Name = 'malformed'; Values = @('not-a-number') },
        [pscustomobject]@{ Name = 'repeated'; Values = @('0', '1') },
        [pscustomobject]@{ Name = 'blank'; Values = @('') },
        [pscustomobject]@{ Name = 'negative'; Values = @('-1') },
        [pscustomobject]@{ Name = 'overflow'; Values = @('9223372036854775808') },
        [pscustomobject]@{ Name = 'fractional'; Values = @('1.0') }
    )
    foreach ($invalidLastEventId in $invalidLastEventIds) {
        Assert-ObservationProblem `
            -Client $httpClient `
            -Uri "$sessionUri/stream" `
            -Headers @{ 'Last-Event-ID' = $invalidLastEventId.Values } `
            -ExpectedStatus 400 `
            -ExpectedErrorCode 'INVALID_EVENT_CURSOR'
    }

    $invalidLimits = @(
        [pscustomobject]@{ Name = 'malformed'; Query = 'limit=not-a-number' },
        [pscustomobject]@{ Name = 'repeated'; Query = 'limit=1&limit=2' },
        [pscustomobject]@{ Name = 'blank'; Query = 'limit=' },
        [pscustomobject]@{ Name = 'negative'; Query = 'limit=-1' },
        [pscustomobject]@{ Name = 'overflow'; Query = 'limit=2147483648' },
        [pscustomobject]@{ Name = 'zero'; Query = 'limit=0' },
        [pscustomobject]@{ Name = 'above-maximum'; Query = 'limit=1001' }
    )
    foreach ($invalidLimit in $invalidLimits) {
        Assert-ObservationProblem `
            -Client $httpClient `
            -Uri "$sessionUri/events?after=0&$($invalidLimit.Query)" `
            -ExpectedStatus 400 `
            -ExpectedErrorCode 'INVALID_EVENT_LIMIT'
    }

    $precedenceSse = Invoke-ObservationSse `
        -Client $httpClient `
        -Uri "$sessionUri/stream?after=0" `
        -Headers @{ 'Last-Event-ID' = '9223372036854775807' } `
        -Description 'Query cursor precedence stream' `
        -MaximumDataEvents 1 `
        -StopAfterHeartbeat
    Assert-SseMetadata -Sse $precedenceSse -Description 'Query cursor precedence stream'
    $precedenceDataEvents = @($precedenceSse.DataEvents)
    Assert-StrictlyIncreasingSseSequences `
        -Events $precedenceDataEvents `
        -AfterSequence 0 `
        -Description 'Query cursor precedence stream'
    if ([long]$precedenceDataEvents[0].Sequence -ne [long]$firstEvents[0].sequence) {
        throw 'Query after did not take precedence over Last-Event-ID.'
    }

    $lastEventIdResumeAfter = [long]$precedenceDataEvents[-1].Sequence
    $lastEventIdSse = Invoke-ObservationSse `
        -Client $httpClient `
        -Uri "$sessionUri/stream" `
        -Headers @{ 'Last-Event-ID' = $lastEventIdResumeAfter.ToString() } `
        -Description 'Last-Event-ID resume stream' `
        -MaximumDataEvents 1 `
        -StopAfterHeartbeat
    Assert-SseMetadata -Sse $lastEventIdSse -Description 'Last-Event-ID resume stream'
    $lastEventIdDataEvents = @($lastEventIdSse.DataEvents)
    Assert-StrictlyIncreasingSseSequences `
        -Events $lastEventIdDataEvents `
        -AfterSequence $lastEventIdResumeAfter `
        -Description 'Last-Event-ID resume stream'

    $sseResumeAfter = [long]$lastEventIdDataEvents[-1].Sequence
    $resumedSse = Invoke-ObservationSse `
        -Client $httpClient `
        -Uri "$sessionUri/stream?after=$sseResumeAfter" `
        -Description 'SSE resume stream' `
        -MaximumDataEvents 1 `
        -StopAfterHeartbeat
    Assert-SseMetadata -Sse $resumedSse -Description 'SSE resume stream'
    $resumedSseDataEvents = @($resumedSse.DataEvents)
    Assert-StrictlyIncreasingSseSequences `
        -Events $resumedSseDataEvents `
        -AfterSequence $sseResumeAfter `
        -Description 'SSE resume stream'
    if ([long]$resumedSseDataEvents[0].Sequence -le $sseResumeAfter) {
        throw 'SSE resume redelivered an event at or before its cursor.'
    }

    $rolloverRefreshes = 16
    for ($index = 0; $index -lt $rolloverRefreshes; $index++) {
        $capturesBeforeRefresh = [long]$status.metrics.capturesSucceeded
        $refresh = Invoke-RestMethod -Method Post -Uri "$sessionUri/refresh"
        if (-not $refresh.accepted) {
            throw "Rollover refresh $($index + 1) was not accepted."
        }

        $status = Wait-ForObservationCaptures `
            -SessionUri $sessionUri `
            -MinimumCaptures ($capturesBeforeRefresh + 1)
    }

    $rolloverPage = Invoke-RestMethod -Uri "$sessionUri/events?after=0&limit=1000"
    $rolloverEvents = @($rolloverPage.events)
    if (-not $rolloverPage.cursorGap) {
        throw 'Rollover event page did not report a cursor gap.'
    }

    if ($rolloverEvents.Count -ne 32 -or [long]$rolloverPage.earliestAvailableSequence -le 1) {
        throw 'Rollover event page did not retain exactly the configured bounded journal capacity.'
    }

    $rolloverSse = Invoke-ObservationSse `
        -Client $httpClient `
        -Uri "$sessionUri/stream?after=0" `
        -Description 'Rollover SSE stream' `
        -MaximumDataEvents $rolloverEvents.Count
    Assert-SseMetadata -Sse $rolloverSse -Description 'Rollover SSE stream'
    $rolloverFrames = @($rolloverSse.Frames)
    $rolloverDataEvents = @($rolloverSse.DataEvents)
    $cursorGapIndex = -1
    $firstDataIndex = -1
    for ($index = 0; $index -lt $rolloverFrames.Count; $index++) {
        if ($rolloverFrames[$index].Event -eq 'cursor-gap' -and $cursorGapIndex -lt 0) {
            $cursorGapIndex = $index
        }

        if ($null -ne $rolloverFrames[$index].Sequence -and $firstDataIndex -lt 0) {
            $firstDataIndex = $index
        }
    }

    if ($cursorGapIndex -lt 0 -or $firstDataIndex -lt 0 -or $cursorGapIndex -ge $firstDataIndex) {
        throw 'SSE did not emit cursor-gap before its retained events.'
    }

    Assert-StrictlyIncreasingSseSequences `
        -Events $rolloverDataEvents `
        -AfterSequence 0 `
        -Description 'Rollover SSE stream'
    if ([long]$rolloverDataEvents[0].Sequence -ne [long]$rolloverPage.earliestAvailableSequence) {
        throw 'SSE rollover stream did not start at the earliest retained sequence.'
    }

    $quietAfter = [long]$rolloverPage.nextAfterSequence
    $quietSse = Invoke-ObservationSse `
        -Client $httpClient `
        -Uri "$sessionUri/stream?after=$quietAfter" `
        -Description 'Quiet SSE stream' `
        -StopAfterHeartbeat `
        -TimeoutSeconds 25
    Assert-SseMetadata -Sse $quietSse -Description 'Quiet SSE stream'
    if ($quietSse.HeartbeatCount -lt 1 -or @($quietSse.DataEvents).Count -ne 0) {
        throw 'Quiet SSE stream did not emit a heartbeat without data events.'
    }

    $terminalCancellation = [System.Threading.CancellationTokenSource]::new()
    try {
        $terminalCancellation.CancelAfter([TimeSpan]::FromSeconds(30))
        $terminalOperation = Start-ObservationGet `
            -Client $httpClient `
            -Uri "$sessionUri/stream?after=$quietAfter" `
            -CancellationToken $terminalCancellation.Token
        Start-Sleep -Milliseconds 250
        $stoppedStatus = Invoke-RestMethod -Method Delete -Uri $sessionUri
        if ($stoppedStatus.state -ne 'stopped') {
            throw "Observation stop did not return the stopped terminal state: '$($stoppedStatus.state)'."
        }

        $terminalSse = Read-ObservationSse `
            -Operation $terminalOperation `
            -CancellationSource $terminalCancellation `
            -Description 'Terminal SSE stream' `
            -ReadToEnd
    }
    finally {
        $terminalCancellation.Dispose()
    }

    Assert-SseMetadata -Sse $terminalSse -Description 'Terminal SSE stream'
    $terminalDataEvents = @($terminalSse.DataEvents)
    Assert-StrictlyIncreasingSseSequences `
        -Events $terminalDataEvents `
        -AfterSequence $quietAfter `
        -Description 'Terminal SSE stream'
    if (-not $terminalSse.ReachedEnd) {
        throw 'Terminal SSE stream did not drain and close.'
    }

    $terminalEventNames = @($terminalDataEvents | ForEach-Object { $_.Event })
    if ($terminalEventNames -notcontains 'sessionStopping' -or
        $terminalEventNames -notcontains 'sessionStopped') {
        throw 'Terminal SSE stream did not drain both terminal lifecycle events.'
    }

    $stopped = $true
    Write-Host 'PASS observation API smoke (privacy-safe paging and SSE checks)'
    [pscustomobject]@{
        Handle = $Handle
        CapturesSucceeded = $status.metrics.capturesSucceeded
        FirstPageNextAfterSequence = $firstNext
        ResumedPageNextAfterSequence = $resumedNext
        ResumedEventCount = $resumedEvents.Count
        RestCursorChecks = $invalidCursorQueries.Count
        SseQueryCursorChecks = $invalidCursorQueries.Count
        SseLastEventIdChecks = $invalidLastEventIds.Count
        PageLimitChecks = $invalidLimits.Count
        LastEventIdResumeChecks = 1
        RolloverRetainedEventCount = $rolloverDataEvents.Count
        QuietHeartbeats = $quietSse.HeartbeatCount
        TerminalDrainEventCount = $terminalDataEvents.Count
        SseNoStore = $true
        State = $stoppedStatus.state
        Passed = $true
    }
}
finally {
    if (-not $stopped -and $null -ne $session -and
        -not [string]::IsNullOrWhiteSpace($session.sessionId)) {
        $escapedSessionId = [Uri]::EscapeDataString([string]$session.sessionId)
        try {
            Invoke-RestMethod -Method Delete `
                -Uri "$base/v1/observations/$escapedSessionId" | Out-Null
        }
        catch {
            Write-Warning "Observation cleanup failed: $($_.Exception.Message)"
        }
    }

    $httpClient.Dispose()
}
