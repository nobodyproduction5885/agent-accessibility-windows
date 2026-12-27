using System.Diagnostics;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Observation;
using AgentAccess.State;

var tests = new List<(string Name, Func<Task> Run)>
{
    ("Journal sequences are monotonic and bounded", JournalIsMonotonicAndBounded),
    ("Journal reports cursor gaps after rollover", JournalReportsCursorGap),
    ("Journal waiters wake on append", JournalWaitersWake),
    ("Journal rejects unsafe cursors and limits", JournalRejectsUnsafeInputs),
    ("Terminal journal pages drain without an empty poll", TerminalJournalPagesDrain),
    ("Observation options reject unsupported schemas", OptionsRejectUnsupportedSchema),
    ("Observation options reject unsafe ranges", OptionsRejectUnsafeRanges),
    ("Observation capture bounds flow unchanged", ObservationCaptureBoundsFlow),
    ("Observation JSON rejects unknown members", ObservationJsonRejectsUnknownMembers),
    ("Initial and manual refresh captures are recorded", InitialAndManualRefreshCapture),
    ("Burst signals are coalesced", BurstSignalsAreCoalesced),
    ("Bounded signal channels report drops", BoundedSignalsReportDrops),
    ("Provider dropped counts reach metrics", ProviderDroppedCountsReachMetrics),
    ("Sustained signal floods retain bounded recapture progress", SustainedSignalFloodRemainsBounded),
    ("Duplicate window sessions are rejected", DuplicateWindowSessionsAreRejected),
    ("Unavailable windows fail closed", UnavailableWindowFailsClosed),
    ("Window loss during subscription is terminal", WindowLossDuringSubscriptionIsTerminal),
    ("Window loss is terminal", WindowLossIsTerminal),
    ("Provider generation loss is terminal and recoverable", ProviderGenerationLossIsTerminalAndRecoverable),
    ("Consecutive provider failures are terminal", ProviderFailureLimitIsTerminal),
    ("Provider capture timeout fails closed", ProviderTimeoutFailsClosed),
    ("Timeout remains logical while cleanup is blocked", TimeoutDoesNotWaitForBlockedCleanup),
    ("Cleanup reservations remain bounded", CleanupReservationsRemainBounded),
    ("Stop is idempotent", StopIsIdempotent),
    ("Explicit stop joins exact-window cleanup", ExplicitStopJoinsExactWindowCleanup),
    ("Canceled stop wait preserves mandatory cleanup", CanceledStopWaitPreservesMandatoryCleanup),
    ("Operator stop flushes pending provider drop evidence", OperatorStopFlushesPendingProviderDropEvidence),
    ("Refresh is rejected once stop commits", RefreshAfterStopIsRejected),
    ("Terminal session retention is bounded", TerminalRetentionIsBounded),
    ("Observation events omit UI content", ObservationEventsOmitUiContent),
    ("Wrong-window snapshots fail closed", WrongWindowSnapshotFailsClosed),
    ("Same-handle process drift fails closed", SameHandleProcessDriftFailsClosed),
    ("Stop during capture prevents late publication", StopDuringCapturePreventsLatePublication),
    ("Concurrent starts use one subscription", ConcurrentStartsUseOneSubscription),
    ("Provider callbacks do not block on lifecycle locks", ProviderCallbacksDoNotBlockOnLifecycleLocks),
    ("Window close during a lifecycle-locked capture is terminal", WindowCloseDuringLockedCaptureIsTerminal),
    ("Provider generation loss survives a lifecycle-locked capture", ProviderGenerationLossDuringLockedCaptureIsTerminal),
    ("Session teardown stops and disposes its signal source", SessionTeardownCleansSignalSource),
    ("Manager disposal cannot leave a starting session live", ManagerDisposeDuringStartCleansSession),
    ("Direct start cancellation stops the session", DirectStartCancellationStopsSession),
    ("Canceled manager start retains its cleanup reservation", CanceledManagerStartRetainsReservation),
    ("Stop failure with successful disposal releases the exact-window reservation", StopFailureWithSuccessfulDisposeReleasesReservation),
    ("Cleanup failure retains the exact-window reservation", CleanupFailureRetainsReservation),
    ("Disposed managers reject new sessions", DisposedManagersRejectNewSessions)
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"PASS  {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}: {ex.Message}");
    }
}

Console.WriteLine();
Console.WriteLine($"{tests.Count - failures}/{tests.Count} observation self-tests passed.");
Environment.ExitCode = failures == 0 ? 0 : 1;

static Task JournalIsMonotonicAndBounded()
{
    var journal = new BoundedObservationJournal(32);
    for (var index = 0; index < 40; index++)
    {
        var item = index;
        journal.Append(sequence => Event(sequence, $"snapshot-{item}"));
    }

    var page = journal.Read("obs_test", afterSequence: 8, limit: 100);
    Assert(page.Events.Count == 32, "journal did not retain its bounded capacity");
    Assert(page.Events[0].Sequence == 9, "unexpected earliest retained sequence");
    Assert(page.Events[^1].Sequence == 40, "unexpected latest retained sequence");
    Assert(page.Events.Zip(page.Events.Skip(1)).All(pair =>
        pair.First.Sequence < pair.Second.Sequence), "event sequence was not monotonic");
    Assert(page.NextAfterSequence == 40, "next event cursor was not retained");
    return Task.CompletedTask;
}

static Task JournalReportsCursorGap()
{
    var journal = new BoundedObservationJournal(32);
    for (var index = 0; index < 40; index++)
    {
        journal.Append(sequence => Event(sequence));
    }

    var page = journal.Read("obs_test", afterSequence: 0, limit: 100);
    Assert(page.CursorGap, "journal rollover did not report a cursor gap");
    Assert(page.EarliestAvailableSequence == 9, "incorrect rollover cursor floor");
    Assert(page.LatestSequence == 40, "incorrect latest event sequence");
    Assert(page.NextAfterSequence == 40, "incorrect next cursor");
    return Task.CompletedTask;
}

static async Task JournalWaitersWake()
{
    var journal = new BoundedObservationJournal(32);
    var waiter = journal.WaitForAppendAsync(0, TimeSpan.FromSeconds(2));
    await Task.Delay(20);
    journal.Append(sequence => Event(sequence));
    await waiter;
}

static Task JournalRejectsUnsafeInputs()
{
    var journal = new BoundedObservationJournal(32);
    AssertThrows<UiObservationValidationException>(() => journal.Read("obs_test", -1, 20));
    AssertThrows<UiObservationValidationException>(() => journal.Read("obs_test", 0, 0));
    AssertThrows<UiObservationValidationException>(() => journal.Read("obs_test", 0, 1001));
    return Task.CompletedTask;
}

static Task TerminalJournalPagesDrain()
{
    var journal = new BoundedObservationJournal(512);
    for (var index = 0; index < 250; index++)
    {
        journal.Append(sequence => Event(sequence));
    }

    var first = journal.Read("obs_test", afterSequence: 0, limit: 200);
    Assert(first.Events.Count == 200, "first terminal-sized page was unexpectedly short");
    Assert(first.HasUnreadEventsAfter(first.NextAfterSequence),
        "a full terminal page did not report retained unread events");

    var second = journal.Read("obs_test", first.NextAfterSequence, limit: 200);
    Assert(second.Events.Count == 50, "second terminal page did not contain the remainder");
    Assert(!second.HasUnreadEventsAfter(second.NextAfterSequence),
        "the fully drained terminal journal still reported unread events");
    return Task.CompletedTask;
}

static Task OptionsRejectUnsupportedSchema()
{
    _ = UiObservationOptions.Validate(Request(42) with
    {
        SchemaVersion = AgentAccessObservationVersion.LegacyStartSchema
    });
    AssertThrows<UiObservationValidationException>(() =>
        UiObservationOptions.Validate(Request(42) with { SchemaVersion = "99.0" }));
    return Task.CompletedTask;
}

static Task OptionsRejectUnsafeRanges()
{
    AssertThrows<UiObservationValidationException>(() =>
        UiObservationOptions.Validate(Request(42) with { SignalCapacity = 1 }));
    AssertThrows<UiObservationValidationException>(() =>
        UiObservationOptions.Validate(Request(42) with { CaptureTimeoutMs = 10 }));
    AssertThrows<UiObservationValidationException>(() =>
        UiObservationOptions.Validate(Request(42) with { MaxDepth = 0 }));
    AssertThrows<UiObservationValidationException>(() =>
        UiObservationOptions.Validate(Request(42) with { MaxElements = 10_001 }));
    AssertThrows<UiObservationValidationException>(() =>
        UiObservationOptions.Validate(Request(42) with { MaxValueLength = -1 }));
    AssertThrows<UiObservationValidationException>(() =>
        UiObservationOptions.Validate(Request(0)));
    return Task.CompletedTask;
}

static async Task ObservationCaptureBoundsFlow()
{
    await using var harness = new TestHarness();
    var request = Request(42) with
    {
        MaxDepth = 7,
        MaxElements = 80,
        MaxValueLength = 40
    };
    var status = await harness.Manager.StartAsync(request);
    Assert(
        harness.Snapshots.LastBounds
            == new UiCaptureBounds(7, 80, 40),
        "observation capture bounds did not flow unchanged");
    await harness.Manager.StopAsync(status.SessionId);
}

static Task ObservationJsonRejectsUnknownMembers()
{
    var json =
        $"{{\"schemaVersion\":\"{AgentAccessObservationVersion.Schema}\",\"nativeWindowHandle\":42,\"unexpected\":true}}";
    AssertThrows<JsonException>(() =>
        JsonSerializer.Deserialize<UiObservationStartRequest>(
            json,
            AgentAccessJson.CreateOptions()));
    return Task.CompletedTask;
}

static async Task InitialAndManualRefreshCapture()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42));
    Assert(status.Metrics.CapturesSucceeded == 1, "initial capture was not recorded");
    Assert(harness.Manager.RequestRefresh(status.SessionId), "manual refresh was rejected");
    await WaitUntil(() => harness.Status(status.SessionId).Metrics.CapturesSucceeded >= 2);

    var page = harness.Manager.ReadEvents(status.SessionId, 0, 200);
    Assert(page.Events.Count(item => item.Kind == UiObservationEventKind.SnapshotCaptured) >= 2,
        "capture events were not recorded");
    await harness.Manager.StopAsync(status.SessionId);
}

static async Task BurstSignalsAreCoalesced()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42) with { DebounceMs = 75 });
    for (var index = 0; index < 6; index++)
    {
        await harness.Signals.Last.EmitAsync(UiObservationSignalKind.PropertyChanged);
    }

    await WaitUntil(() => harness.Status(status.SessionId).Metrics.CapturesSucceeded >= 2);
    var metrics = harness.Status(status.SessionId).Metrics;
    Assert(metrics.SignalsCoalesced >= 5, "burst signals were not coalesced into one recapture");
    Assert(metrics.CapturesSucceeded == 2, "one signal burst produced more than one recapture");
    await harness.Manager.StopAsync(status.SessionId);
}

static async Task BoundedSignalsReportDrops()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42) with
    {
        DebounceMs = 500,
        SignalCapacity = 8
    });

    for (var index = 0; index < 100; index++)
    {
        await harness.Signals.Last.EmitAsync(UiObservationSignalKind.StructureChanged);
    }

    Assert(harness.Manager.RequestRefresh(status.SessionId),
        "manual refresh was not accepted while a bounded signal queue was full");
    await WaitUntil(() => harness.Status(status.SessionId).Metrics.SignalsDropped > 0);
    await WaitUntil(() => harness.Manager.ReadEvents(status.SessionId, 0, 200).Events.Any(item =>
        item.Kind == UiObservationEventKind.SignalsDropped
        && item.ErrorCode == "SIGNAL_BUFFER_FULL"));
    await WaitUntil(() => harness.Manager.ReadEvents(status.SessionId, 0, 200).Events.Any(item =>
        item.Kind == UiObservationEventKind.SignalBatchReceived
        && item.Signals.Contains(UiObservationSignalKind.ManualRefresh)));
    await harness.Manager.StopAsync(status.SessionId);
}

static async Task ProviderDroppedCountsReachMetrics()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42) with
    {
        DebounceMs = 25
    });
    await harness.Signals.Last.EmitAsync(
        UiObservationSignalKind.PropertyChanged,
        droppedBefore: 7);
    await WaitUntil(() =>
        harness.Status(status.SessionId).Metrics.SignalsDropped == 7);
    await WaitUntil(() => harness.Manager
        .ReadEvents(status.SessionId, 0, 200)
        .Events.Any(item =>
            item.Kind == UiObservationEventKind.SignalsDropped
            && item.ErrorCode == "SIGNAL_BUFFER_FULL"));
    await harness.Manager.StopAsync(status.SessionId);
}

static async Task SustainedSignalFloodRemainsBounded()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42) with
    {
        DebounceMs = 25,
        SignalCapacity = 8
    });
    var signal = harness.Signals.Last;
    using var cancellation = new CancellationTokenSource();
    var producer = Task.Run(async () =>
    {
        while (!cancellation.IsCancellationRequested)
        {
            await signal.EmitAsync(UiObservationSignalKind.PropertyChanged);
            await Task.Yield();
        }
    });

    try
    {
        await WaitUntil(() => harness.Status(status.SessionId).Metrics.CapturesSucceeded >= 3);
        var metrics = harness.Status(status.SessionId).Metrics;
        Assert(metrics.SignalsDropped > 0,
            "a sustained bounded signal flood did not report dropped callbacks");
        Assert(metrics.CapturesSucceeded >= 3,
            "a sustained signal flood deferred every bounded recapture");
    }
    finally
    {
        cancellation.Cancel();
        await producer;
    }

    await harness.Manager.StopAsync(status.SessionId);
}

static async Task DuplicateWindowSessionsAreRejected()
{
    await using var harness = new TestHarness();
    var first = await harness.Manager.StartAsync(Request(42));
    await AssertThrowsAsync<UiObservationConflictException>(() =>
        harness.Manager.StartAsync(Request(42)));
    await harness.Manager.StopAsync(first.SessionId);
}

static async Task UnavailableWindowFailsClosed()
{
    await using var harness = new TestHarness();
    harness.Probe.SetAlive(42, false);
    await AssertThrowsAsync<UiObservationWindowUnavailableException>(() =>
        harness.Manager.StartAsync(Request(42)));
    Assert(harness.Snapshots.CaptureCount == 0, "capture ran for an unavailable target");
}

static async Task WindowLossDuringSubscriptionIsTerminal()
{
    var probe = new FakeWindowProbe();
    var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var signals = new FakeSignalSourceFactory
    {
        NextStartGate = startGate.Task,
        NextStartException = new InvalidOperationException("synthetic provider startup failure")
    };
    await using var manager = new UiObservationSessionManager(
        new FakeSnapshotSource(),
        signals,
        probe,
        new SnapshotDiffer());

    var start = manager.StartAsync(Request(42));
    await WaitUntil(() => signals.Last.StartCount == 1);
    probe.SetAlive(42, false);
    startGate.TrySetResult();

    var status = await start;
    Assert(status.State == UiObservationSessionState.WindowLost,
        "a target lost during signal subscription was not classified as windowLost");
    Assert(status.TerminalErrorCode == "WINDOW_UNAVAILABLE",
        "window loss during subscription did not use the unavailable-window code");
    Assert(manager.ReadEvents(status.SessionId, 0, 200).Events.Any(item =>
            item.Kind == UiObservationEventKind.WindowLost),
        "window loss during subscription did not publish the terminal event");
}

static async Task WindowLossIsTerminal()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42));
    await harness.Signals.Last.EmitAsync(UiObservationSignalKind.WindowClosed);
    await WaitUntil(() => harness.Status(status.SessionId).State == UiObservationSessionState.WindowLost);
    var terminal = harness.Status(status.SessionId);
    Assert(terminal.TerminalErrorCode == "WINDOW_CLOSED", "window loss error code was not retained");
    var page = harness.Manager.ReadEvents(status.SessionId, 0, 200);
    Assert(page.Events.Any(item => item.Kind == UiObservationEventKind.WindowLost),
        "terminal status became visible before the retained window-loss event");
    Assert(terminal.NewestRetainedEventSequence == page.LatestSequence,
        "terminal status did not expose the same journal high-water mark as its readable event page");
}

static async Task ProviderGenerationLossIsTerminalAndRecoverable()
{
    await using var harness = new TestHarness();
    var started = await harness.Manager.StartAsync(Request(42) with
    {
        DebounceMs = 500,
        SignalCapacity = 8
    });
    var failedGenerationSource = harness.Signals.Last;
    for (var index = 0; index < 100; index++)
    {
        await failedGenerationSource.EmitAsync(
            UiObservationSignalKind.StructureChanged);
    }

    await failedGenerationSource.EmitAsync(
        UiObservationSignalKind.ProviderGenerationLost);

    UiObservationSessionStatus? terminal = null;
    UiObservationEventPage? pageAtTerminal = null;
    await WaitUntil(() =>
    {
        var current = harness.Status(started.SessionId);
        if (!current.IsTerminal)
        {
            return false;
        }

        terminal = current;
        pageAtTerminal = harness.Manager.ReadEvents(
            started.SessionId,
            0,
            200);
        return true;
    });

    var terminalStatus = terminal
        ?? throw new InvalidOperationException(
            "provider generation loss did not produce terminal status");
    var terminalPage = pageAtTerminal
        ?? throw new InvalidOperationException(
            "provider generation loss did not produce a terminal event page");
    Assert(terminalStatus.State == UiObservationSessionState.Faulted,
        "provider generation loss did not fault the old session");
    Assert(terminalStatus.TerminalErrorCode == "PROVIDER_GENERATION_LOST",
        "provider generation loss did not retain its stable terminal code");
    var terminalEvent = terminalPage.Events.SingleOrDefault(item =>
            item.Kind == UiObservationEventKind.ProviderGenerationLost)
        ?? throw new InvalidOperationException(
            "terminal status became visible before a provider-generation-lost event was readable");
    Assert(terminalEvent.ErrorCode == "PROVIDER_GENERATION_LOST",
        "provider-generation-lost event did not retain its stable code");
    Assert(terminalEvent.Signals.SequenceEqual(
            [UiObservationSignalKind.ProviderGenerationLost]),
        "provider-generation-lost event did not retain its exact terminal signal");
    var terminalJson = JsonSerializer.Serialize(
        terminalEvent,
        AgentAccessJson.CreateOptions());
    Assert(terminalJson.Contains(
            "\"kind\":\"providerGenerationLost\"",
            StringComparison.Ordinal)
        && terminalJson.Contains(
            "\"signals\":[\"providerGenerationLost\"]",
            StringComparison.Ordinal)
        && terminalJson.Contains(
            $"\"schemaVersion\":\"{AgentAccessObservationVersion.Schema}\"",
            StringComparison.Ordinal),
        "provider generation loss did not serialize through the current strict contract");
    var roundTripEvent = JsonSerializer.Deserialize<UiObservationEvent>(
            terminalJson,
            AgentAccessJson.CreateOptions())
        ?? throw new InvalidOperationException(
            "provider generation loss did not deserialize through the strict contract");
    Assert(roundTripEvent.Kind
            == UiObservationEventKind.ProviderGenerationLost
        && roundTripEvent.ErrorCode == "PROVIDER_GENERATION_LOST",
        "provider generation loss changed during strict JSON round-trip");
    Assert(!terminalPage.Events.Any(item =>
            item.Kind == UiObservationEventKind.WindowLost
            || item.ErrorCode is "WINDOW_CLOSED" or "WINDOW_UNAVAILABLE"),
        "provider generation loss was translated into ordinary window loss");
    Assert(terminalStatus.NewestRetainedEventSequence
            == terminalPage.LatestSequence,
        "provider terminal status did not expose its readable journal high-water mark");
    Assert(!harness.Manager.RequestRefresh(started.SessionId),
        "the old generation accepted refresh work after terminal loss");

    await WaitUntil(() => failedGenerationSource.StopCompletedCount == 1);
    var capturesBeforeRecovery = harness.Snapshots.CaptureCount;
    var recovered = await harness.Manager.StartAsync(Request(42));
    Assert(recovered.SessionId != started.SessionId,
        "provider recovery reused the old observation session");
    Assert(recovered.State == UiObservationSessionState.Running,
        "a fresh same-handle observation did not start after recovery");
    Assert(harness.Snapshots.CaptureCount == capturesBeforeRecovery + 1,
        "the recovered session did not perform exactly one fresh initial capture");
    Assert(harness.Status(started.SessionId).TerminalErrorCode
            == "PROVIDER_GENERATION_LOST",
        "starting a recovered session changed the old terminal outcome");
    await harness.Manager.StopAsync(recovered.SessionId);
}

static async Task ProviderFailureLimitIsTerminal()
{
    await using var harness = new TestHarness();
    harness.Snapshots.Behavior = (attempt, _) =>
        attempt == 1
            ? Task.FromResult(FakeSnapshotSource.CreateSnapshot(attempt, 42))
            : Task.FromException<UiSnapshot>(new InvalidOperationException("synthetic provider failure"));

    var status = await harness.Manager.StartAsync(Request(42) with
    {
        DebounceMs = 25,
        MaxConsecutiveFailures = 2
    });
    await harness.Signals.Last.EmitAsync(UiObservationSignalKind.PropertyChanged);
    await WaitUntil(() => harness.Status(status.SessionId).Metrics.CapturesFailed >= 1);
    await harness.Signals.Last.EmitAsync(UiObservationSignalKind.PropertyChanged);
    await WaitUntil(() => harness.Status(status.SessionId).State == UiObservationSessionState.Faulted);
    Assert(harness.Status(status.SessionId).Metrics.CapturesFailed == 2,
        "failure threshold did not count consecutive failures");
}

static async Task ProviderTimeoutFailsClosed()
{
    await using var harness = new TestHarness();
    var lateCapture = new TaskCompletionSource<UiSnapshot>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    harness.Snapshots.Behavior = (_, _) => lateCapture.Task;

    var stopwatch = Stopwatch.StartNew();
    var status = await harness.Manager.StartAsync(Request(42) with
    {
        CaptureTimeoutMs = 100
    });
    stopwatch.Stop();
    Assert(stopwatch.Elapsed < TimeSpan.FromSeconds(1),
        "timeout did not fail the observation session promptly");
    Assert(status.State == UiObservationSessionState.Faulted, "timeout did not fault the session");
    Assert(status.Metrics.CapturesTimedOut == 1, "timeout metric was not recorded");
    Assert(status.LatestSnapshotId is null, "late provider completion incorrectly published a snapshot");
    Assert(!harness.Manager.RequestRefresh(status.SessionId),
        "timed-out session accepted a future capture request");
    Assert(harness.Snapshots.CaptureCount == 1, "timed-out session scheduled another capture");

    lateCapture.TrySetResult(FakeSnapshotSource.CreateSnapshot(1, 42));
    await WaitUntil(() => harness.Snapshots.ActiveCaptures == 0);
    Assert(harness.Manager.GetLatestSnapshot(status.SessionId) is null,
        "late provider completion published a snapshot after timeout");
}

static async Task TimeoutDoesNotWaitForBlockedCleanup()
{
    var lateCapture = new TaskCompletionSource<UiSnapshot>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var snapshots = new FakeSnapshotSource { Behavior = (_, _) => lateCapture.Task };
    var signals = new FakeSignalSourceFactory { NextStopGate = stopGate.Task };
    await using var manager = new UiObservationSessionManager(
        snapshots,
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer());

    var stopwatch = Stopwatch.StartNew();
    var timedOut = await manager.StartAsync(Request(42) with { CaptureTimeoutMs = 100 });
    stopwatch.Stop();
    var timedOutSignal = signals.Last;

    Assert(stopwatch.Elapsed < TimeSpan.FromSeconds(1),
        "timeout waited for blocked signal-source cleanup");
    Assert(timedOut.State == UiObservationSessionState.Faulted,
        "timeout did not publish a logical terminal state");
    await WaitUntil(() => timedOutSignal.StopCount == 1);
    await AssertThrowsAsync<UiObservationConflictException>(() => manager.StartAsync(Request(42)));

    lateCapture.TrySetResult(FakeSnapshotSource.CreateSnapshot(1, 42));
    stopGate.TrySetResult();
    await WaitUntil(() => snapshots.ActiveCaptures == 0);
    await WaitUntil(() => timedOutSignal.StopCompletedCount == 1);
    await Task.Delay(25);
    var replacement = await manager.StartAsync(Request(42));
    Assert(replacement.State == UiObservationSessionState.Running,
        "exact-window reservation was not released after successful cleanup");
    await manager.StopAsync(replacement.SessionId);
}

static async Task CleanupReservationsRemainBounded()
{
    var lateCapture = new TaskCompletionSource<UiSnapshot>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var snapshots = new FakeSnapshotSource { Behavior = (_, _) => lateCapture.Task };
    var signals = new FakeSignalSourceFactory();
    await using var manager = new UiObservationSessionManager(
        snapshots,
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer(),
        new UiObservationManagerOptions(MaximumSessions: 2, MaximumTerminalSessions: 2));

    for (var handle = 40L; handle < 42L; handle++)
    {
        signals.NextStopGate = stopGate.Task;
        var status = await manager.StartAsync(Request(handle) with { CaptureTimeoutMs = 100 });
        Assert(status.State == UiObservationSessionState.Faulted,
            "timed-out cleanup reservation did not become terminal");
    }

    await AssertThrowsAsync<UiObservationConflictException>(() => manager.StartAsync(Request(44)));
    Assert(manager.List().Count == 2,
        "cleanup-pending reservations exceeded their configured bounded capacity");

    lateCapture.TrySetResult(FakeSnapshotSource.CreateSnapshot(1, 42));
    stopGate.TrySetResult();
    await WaitUntil(() => snapshots.ActiveCaptures == 0);
    await Task.Delay(25);
    var replacement = await manager.StartAsync(Request(44));
    await manager.StopAsync(replacement.SessionId);
}

static async Task StopIsIdempotent()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42));
    await Task.WhenAll(
        harness.Manager.StopAsync(status.SessionId),
        harness.Manager.StopAsync(status.SessionId));
    var page = harness.Manager.ReadEvents(status.SessionId, 0, 200);
    Assert(page.Events.Count(item => item.Kind == UiObservationEventKind.SessionStopping) == 1,
        "concurrent stop emitted more than one stopping event");
    Assert(page.Events.Count(item => item.Kind == UiObservationEventKind.SessionStopped) == 1,
        "concurrent stop emitted more than one stopped event");
}

static async Task ExplicitStopJoinsExactWindowCleanup()
{
    var stopGate = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var signals = new FakeSignalSourceFactory
    {
        NextStopGate = stopGate.Task
    };
    await using var manager = new UiObservationSessionManager(
        new FakeSnapshotSource(),
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer());

    var started = await manager.StartAsync(Request(42));
    var stoppedSource = signals.Last;
    var stop = manager.StopAsync(started.SessionId);
    await WaitUntil(() => stoppedSource.StopCount == 1);
    await WaitUntil(() => manager.GetStatus(started.SessionId)?.IsTerminal == true);

    Assert(!stop.IsCompleted,
        "explicit manager stop returned before signal-source cleanup settled");
    await AssertThrowsAsync<UiObservationConflictException>(() =>
        manager.StartAsync(Request(42)));

    stopGate.TrySetResult();
    var stopped = await stop;
    Assert(stopped?.State == UiObservationSessionState.Stopped,
        "explicit manager stop did not return the final stopped status");
    Assert(stoppedSource.StopCompletedCount == 1,
        "explicit manager stop returned before cleanup completed exactly once");

    var replacement = await manager.StartAsync(Request(42));
    Assert(replacement.State == UiObservationSessionState.Running,
        "successful explicit stop did not immediately release the exact-window reservation");
    await manager.StopAsync(replacement.SessionId);
}

static async Task CanceledStopWaitPreservesMandatoryCleanup()
{
    var stopGate = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var signals = new FakeSignalSourceFactory
    {
        NextStopGate = stopGate.Task
    };
    await using var manager = new UiObservationSessionManager(
        new FakeSnapshotSource(),
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer());

    var started = await manager.StartAsync(Request(42));
    var stoppedSource = signals.Last;
    using var cancellation = new CancellationTokenSource();
    var stop = manager.StopAsync(started.SessionId, cancellation.Token);
    await WaitUntil(() => stoppedSource.StopCount == 1);
    cancellation.Cancel();
    await AssertThrowsAsync<OperationCanceledException>(() => stop);

    Assert(stoppedSource.StopCompletedCount == 0,
        "caller cancellation incorrectly completed blocked provider cleanup");
    await AssertThrowsAsync<UiObservationConflictException>(() =>
        manager.StartAsync(Request(42)));

    stopGate.TrySetResult();
    await WaitUntil(() => stoppedSource.StopCompletedCount == 1);
    var replacement = await manager.StartAsync(Request(42));
    Assert(replacement.State == UiObservationSessionState.Running,
        "mandatory cleanup did not release the reservation after the caller canceled its wait");
    await manager.StopAsync(replacement.SessionId);
}

static async Task OperatorStopFlushesPendingProviderDropEvidence()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42) with
    {
        DebounceMs = 5000
    });

    await harness.Signals.Last.EmitAsync(
        UiObservationSignalKind.PropertyChanged,
        droppedBefore: 7);
    await harness.Manager.StopAsync(status.SessionId);

    var finalStatus = harness.Status(status.SessionId);
    var events = harness.Manager.ReadEvents(status.SessionId, 0, 200).Events;
    var droppedIndex = events.ToList().FindIndex(item =>
        item.Kind == UiObservationEventKind.SignalsDropped);
    var stoppedIndex = events.ToList().FindIndex(item =>
        item.Kind == UiObservationEventKind.SessionStopped);

    Assert(droppedIndex >= 0 && stoppedIndex > droppedIndex,
        "operator stop did not journal pending provider drop evidence before SessionStopped");
    Assert(events.Count(item => item.Kind == UiObservationEventKind.SignalsDropped) == 1,
        "operator stop journaled duplicate provider drop evidence");
    Assert(finalStatus.Metrics.SignalsDropped == 7,
        "operator stop did not retain the exact provider drop count in final metrics");
}

static async Task RefreshAfterStopIsRejected()
{
    var probe = new FakeWindowProbe();
    var snapshots = new FakeSnapshotSource();
    var signals = new FakeSignalSourceFactory();
    await using var session = new UiObservationSession(
        "obs_direct",
        42,
        signals.Create(),
        snapshots,
        probe,
        new SnapshotDiffer(),
        UiObservationOptions.Validate(Request(42)));

    await session.StartAsync();
    await session.StopAsync();
    var eventsBeforeRefresh = session.ReadEvents(0, 200).Events.Count;
    Assert(!session.RequestRefresh(), "stopped session accepted a manual refresh");
    Assert(session.ReadEvents(0, 200).Events.Count == eventsBeforeRefresh,
        "stopped session enqueued a refresh event");
}

static async Task TerminalRetentionIsBounded()
{
    var probe = new FakeWindowProbe();
    var snapshots = new FakeSnapshotSource();
    var signals = new FakeSignalSourceFactory();
    await using var manager = new UiObservationSessionManager(
        snapshots,
        signals,
        probe,
        new SnapshotDiffer(),
        new UiObservationManagerOptions(MaximumSessions: 4, MaximumTerminalSessions: 2));

    for (var handle = 100L; handle < 103L; handle++)
    {
        var status = await manager.StartAsync(Request(handle));
        await manager.StopAsync(status.SessionId);
    }

    Assert(manager.List().Count == 2, "terminal session retention was not bounded");
}

static Task ObservationEventsOmitUiContent()
{
    var json = JsonSerializer.Serialize(Event(1, "snap_1"), AgentAccessJson.CreateOptions());
    Assert(!json.Contains("\"name\"", StringComparison.OrdinalIgnoreCase),
        "event contract contains a UI name field");
    Assert(!json.Contains("\"value\"", StringComparison.OrdinalIgnoreCase),
        "event contract contains a UI value field");
    Assert(!json.Contains("automationElement", StringComparison.OrdinalIgnoreCase),
        "event contract contains a raw UIA object field");
    return Task.CompletedTask;
}

static async Task WrongWindowSnapshotFailsClosed()
{
    await using var harness = new TestHarness();
    harness.Snapshots.Behavior = (attempt, _) =>
        Task.FromResult(FakeSnapshotSource.CreateSnapshot(attempt, 43));
    var status = await harness.Manager.StartAsync(Request(42));
    Assert(status.State == UiObservationSessionState.Faulted,
        "wrong-window snapshot did not fault the exact-handle session");
    Assert(status.TerminalErrorCode == "SNAPSHOT_WINDOW_MISMATCH",
        "wrong-window snapshot did not expose the bounded error code");
    Assert(status.LatestSnapshotId is null, "wrong-window snapshot was retained");
}

static async Task SameHandleProcessDriftFailsClosed()
{
    await using var harness = new TestHarness();
    var started = await harness.Manager.StartAsync(Request(42));
    Assert(started.State == UiObservationSessionState.Running,
        "the initial exact-window snapshot did not start the session");
    Assert(started.LatestSnapshotId == "snap_001" && started.RetainedSnapshots == 1,
        "the initial exact-window snapshot was not retained exactly once");

    var failedSource = harness.Signals.Last;
    harness.Snapshots.Behavior = (attempt, _) =>
        Task.FromResult(FakeSnapshotSource.CreateSnapshot(
            attempt,
            42,
            processId: 456));
    Assert(harness.Manager.RequestRefresh(started.SessionId),
        "the process-drift refresh was not accepted");
    await WaitUntil(() => harness.Status(started.SessionId).IsTerminal);

    var terminal = harness.Status(started.SessionId);
    var page = harness.Manager.ReadEvents(started.SessionId, 0, 200);
    var driftCapture = page.Events.SingleOrDefault(item =>
            item.Kind == UiObservationEventKind.CaptureStarted
            && item.Signals.Contains(UiObservationSignalKind.ManualRefresh))
        ?? throw new InvalidOperationException(
            "the process-drift capture-start event was not retained");
    var terminalEvent = page.Events.SingleOrDefault(item =>
            item.Kind == UiObservationEventKind.SessionFaulted
            && item.ErrorCode == "SNAPSHOT_WINDOW_MISMATCH")
        ?? throw new InvalidOperationException(
            "the process-drift terminal event was not retained");

    Assert(terminal.State == UiObservationSessionState.Faulted,
        "same-handle process drift did not fault the bound session");
    Assert(terminal.TerminalErrorCode == "SNAPSHOT_WINDOW_MISMATCH",
        "same-handle process drift did not use the bounded identity-mismatch code");
    Assert(terminal.LatestSnapshotId == "snap_001" && terminal.RetainedSnapshots == 1,
        "same-handle process drift replaced or expanded retained snapshots");
    Assert(harness.Manager.GetLatestSnapshot(started.SessionId)?.Window.ProcessId == 123,
        "same-handle process drift replaced the bound process snapshot");
    Assert(harness.Manager.GetSnapshot(started.SessionId, "snap_002") is null,
        "the drifted process snapshot was retained by identifier");
    Assert(!page.Events.Any(item => item.SnapshotId == "snap_002"),
        "the drifted process snapshot was published in the event journal");
    Assert(terminalEvent.Sequence > driftCapture.Sequence,
        "the identity fault was journaled before its capture attempt");
    Assert(terminal.NewestRetainedEventSequence == terminalEvent.Sequence
            && page.LatestSequence == terminalEvent.Sequence,
        "terminal status became visible without the readable identity-fault event");

    await WaitUntil(() => failedSource.StopCompletedCount == 1);
    Assert(failedSource.StopCount == 1,
        "identity drift did not stop the original signal source exactly once");

    var replacement = await harness.Manager.StartAsync(Request(42));
    Assert(replacement.State == UiObservationSessionState.Running,
        "successful identity-fault cleanup did not release the exact-window reservation");
    Assert(harness.Manager.GetLatestSnapshot(replacement.SessionId)?.Window.ProcessId == 456,
        "the replacement session did not bind its own initial process identity");
    await harness.Manager.StopAsync(replacement.SessionId);
}

static async Task StopDuringCapturePreventsLatePublication()
{
    var probe = new FakeWindowProbe();
    var lateCapture = new TaskCompletionSource<UiSnapshot>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var snapshots = new FakeSnapshotSource
    {
        Behavior = (_, _) => lateCapture.Task
    };
    var signals = new FakeSignalSourceFactory();
    await using var session = new UiObservationSession(
        "obs_direct",
        42,
        signals.Create(),
        snapshots,
        probe,
        new SnapshotDiffer(),
        UiObservationOptions.Validate(Request(42)));

    var start = session.StartAsync();
    await WaitUntil(() => snapshots.ActiveCaptures == 1);
    await session.StopAsync();
    await start;
    Assert(session.Status.State == UiObservationSessionState.Stopped, "stop did not finish cleanly");
    Assert(session.LatestSnapshot is null, "canceled capture published a snapshot after stop");
    var eventsBeforeCompletion = session.ReadEvents(0, 200).Events.Count;
    lateCapture.TrySetResult(FakeSnapshotSource.CreateSnapshot(1, 42));
    await WaitUntil(() => snapshots.ActiveCaptures == 0);
    await Task.Delay(25);
    Assert(session.LatestSnapshot is null, "late stopped capture published a snapshot");
    Assert(session.ReadEvents(0, 200).Events.Count == eventsBeforeCompletion,
        "late stopped capture appended an observation event");
}

static async Task ConcurrentStartsUseOneSubscription()
{
    var probe = new FakeWindowProbe();
    var snapshots = new FakeSnapshotSource();
    var signals = new FakeSignalSourceFactory();
    await using var session = new UiObservationSession(
        "obs_direct",
        42,
        signals.Create(),
        snapshots,
        probe,
        new SnapshotDiffer(),
        UiObservationOptions.Validate(Request(42)));

    await Task.WhenAll(session.StartAsync(), session.StartAsync());
    Assert(signals.Last.StartCount == 1, "concurrent starts registered more than one subscription");
    await session.StopAsync();
}

static async Task ProviderCallbacksDoNotBlockOnLifecycleLocks()
{
    var source = new BlockingSnapshotSource();
    var signal = new FakeSignalSource();
    await using var session = new UiObservationSession(
        "obs_direct",
        42,
        signal,
        source,
        new FakeWindowProbe(),
        new SnapshotDiffer(),
        UiObservationOptions.Validate(Request(42)));

    var start = Task.Run(async () => await session.StartAsync());
    await source.Entered.Task;
    var callback = signal.EmitAsync(UiObservationSignalKind.PropertyChanged).AsTask();
    await callback.WaitAsync(TimeSpan.FromMilliseconds(250));
    Assert(callback.IsCompletedSuccessfully,
        "provider callback waited for a lifecycle-locked capture to return");

    source.Release.TrySetResult();
    await start;
    await WaitUntil(() => session.Status.Metrics.SignalsDropped > 0);
    await session.StopAsync();
}

static async Task WindowCloseDuringLockedCaptureIsTerminal()
{
    var source = new BlockingSnapshotSource();
    var signal = new FakeSignalSource();
    var probe = new FakeWindowProbe();
    await using var session = new UiObservationSession(
        "obs_direct",
        42,
        signal,
        source,
        probe,
        new SnapshotDiffer(),
        UiObservationOptions.Validate(Request(42)));

    var start = Task.Run(async () => await session.StartAsync());
    await source.Entered.Task;
    probe.SetAlive(42, false);
    var callback = signal.EmitAsync(
        UiObservationSignalKind.WindowClosed,
        droppedBefore: 7).AsTask();
    await callback.WaitAsync(TimeSpan.FromMilliseconds(250));
    Assert(callback.IsCompletedSuccessfully,
        "a WindowClosed provider callback blocked on the lifecycle capture gate");

    source.Release.TrySetResult();
    await start;
    Assert(session.Status.State == UiObservationSessionState.WindowLost,
        "a close during a lifecycle-locked capture did not terminalize the session");
    Assert(session.LatestSnapshot is null,
        "a close during a lifecycle-locked capture retained a late snapshot");
    var terminalEvents = session.ReadEvents(0, 200).Events;
    var droppedIndex = terminalEvents.ToList().FindIndex(item =>
        item.Kind == UiObservationEventKind.SignalsDropped);
    var terminalIndex = terminalEvents.ToList().FindIndex(item =>
        item.Kind == UiObservationEventKind.WindowLost);
    Assert(droppedIndex >= 0 && terminalIndex > droppedIndex,
        "provider drop evidence was not journaled before window-loss status");
    // The provider reported seven prior drops, and the current callback is
    // also counted because it could not acquire the lifecycle gate.
    Assert(session.Status.Metrics.SignalsDropped == 8,
        "provider and lifecycle-gate drop metrics were not retained at window loss");
}

static async Task ProviderGenerationLossDuringLockedCaptureIsTerminal()
{
    var source = new BlockingSnapshotSource();
    var signal = new FakeSignalSource();
    await using var session = new UiObservationSession(
        "obs_direct",
        42,
        signal,
        source,
        new FakeWindowProbe(),
        new SnapshotDiffer(),
        UiObservationOptions.Validate(Request(42)));

    var start = Task.Run(async () => await session.StartAsync());
    await source.Entered.Task;
    var callback = signal.EmitAsync(
        UiObservationSignalKind.ProviderGenerationLost).AsTask();
    await callback.WaitAsync(TimeSpan.FromMilliseconds(250));
    Assert(callback.IsCompletedSuccessfully,
        "a ProviderGenerationLost callback blocked on the lifecycle capture gate");

    source.Release.TrySetResult();
    await start;
    Assert(session.Status.State == UiObservationSessionState.Faulted,
        "generation loss during a locked capture did not fault the session");
    Assert(session.Status.TerminalErrorCode == "PROVIDER_GENERATION_LOST",
        "locked-capture generation loss did not retain its stable code");
    Assert(session.LatestSnapshot is null,
        "generation loss retained a snapshot completed by the failed generation");
    Assert(session.ReadEvents(0, 200).Events.Any(item =>
            item.Kind == UiObservationEventKind.ProviderGenerationLost
            && item.ErrorCode == "PROVIDER_GENERATION_LOST"),
        "locked-capture generation loss did not retain its terminal event");
}

static async Task SessionTeardownCleansSignalSource()
{
    await using var harness = new TestHarness();
    var status = await harness.Manager.StartAsync(Request(42));
    var signal = harness.Signals.Last;
    await harness.Manager.StopAsync(status.SessionId);
    Assert(signal.StopCount == 1, "session stop did not remove its exact signal subscription once");
    await harness.Manager.DisposeAsync();
    Assert(signal.DisposeCount == 1, "session disposal did not dispose its signal source once");
}

static async Task ManagerDisposeDuringStartCleansSession()
{
    var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var signals = new FakeSignalSourceFactory { NextStartGate = startGate.Task };
    await using var manager = new UiObservationSessionManager(
        new FakeSnapshotSource(),
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer());

    var start = manager.StartAsync(Request(42));
    await WaitUntil(() => signals.Last.StartCount == 1);
    var dispose = manager.DisposeAsync().AsTask();
    await WaitUntil(() => signals.Last.StopCount == 1);
    startGate.TrySetResult();

    var status = await start;
    await dispose;
    Assert(status.State == UiObservationSessionState.Stopped,
        "manager disposal allowed a starting session to become live");
    Assert(signals.Last.DisposeCount == 1,
        "manager disposal did not dispose the starting signal source");
}

static async Task DirectStartCancellationStopsSession()
{
    var lateCapture = new TaskCompletionSource<UiSnapshot>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var snapshots = new FakeSnapshotSource { Behavior = (_, _) => lateCapture.Task };
    var signal = new FakeSignalSource();
    await using var session = new UiObservationSession(
        "obs_direct",
        42,
        signal,
        snapshots,
        new FakeWindowProbe(),
        new SnapshotDiffer(),
        UiObservationOptions.Validate(Request(42)));
    using var cancellation = new CancellationTokenSource();

    var start = session.StartAsync(cancellation.Token);
    await WaitUntil(() => snapshots.ActiveCaptures == 1);
    cancellation.Cancel();
    await AssertThrowsAsync<OperationCanceledException>(() => start);
    await session.Completion;
    Assert(session.Status.State == UiObservationSessionState.Stopped,
        "direct startup cancellation left a session running");
    Assert(signal.StopCount == 1,
        "direct startup cancellation did not stop the signal source");

    lateCapture.TrySetResult(FakeSnapshotSource.CreateSnapshot(1, 42));
    await WaitUntil(() => snapshots.ActiveCaptures == 0);
    Assert(session.LatestSnapshot is null,
        "direct startup cancellation published a late snapshot");
}

static async Task CanceledManagerStartRetainsReservation()
{
    var lateCapture = new TaskCompletionSource<UiSnapshot>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var snapshots = new FakeSnapshotSource { Behavior = (_, _) => lateCapture.Task };
    var signals = new FakeSignalSourceFactory { NextStopGate = stopGate.Task };
    await using var manager = new UiObservationSessionManager(
        snapshots,
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer());
    using var cancellation = new CancellationTokenSource();

    var start = manager.StartAsync(Request(42), cancellation.Token);
    await WaitUntil(() => snapshots.ActiveCaptures == 1);
    var canceledSignal = signals.Last;
    cancellation.Cancel();
    await AssertThrowsAsync<OperationCanceledException>(() => start);
    await WaitUntil(() => canceledSignal.StopCount == 1);
    await AssertThrowsAsync<UiObservationConflictException>(() => manager.StartAsync(Request(42)));

    lateCapture.TrySetResult(FakeSnapshotSource.CreateSnapshot(1, 42));
    stopGate.TrySetResult();
    await WaitUntil(() => canceledSignal.StopCompletedCount == 1);
    await WaitUntil(() => snapshots.ActiveCaptures == 0);
    await Task.Delay(25);
    var replacement = await manager.StartAsync(Request(42));
    await manager.StopAsync(replacement.SessionId);
}

static async Task StopFailureWithSuccessfulDisposeReleasesReservation()
{
    var signals = new FakeSignalSourceFactory
    {
        NextStopException = new InvalidOperationException("synthetic stop failure")
    };
    await using var manager = new UiObservationSessionManager(
        new FakeSnapshotSource(),
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer());

    var status = await manager.StartAsync(Request(42));
    var failedStopSource = signals.Last;
    await manager.StopAsync(status.SessionId);
    Assert(failedStopSource.StopCount == 1,
        "cleanup did not attempt signal-source stop exactly once");
    Assert(failedStopSource.DisposeCount == 1,
        "failed signal-source stop did not attempt mandatory disposal exactly once");

    var replacement = await manager.StartAsync(Request(42));
    Assert(replacement.SessionId != status.SessionId,
        "successful fallback disposal did not release the exact-window reservation");
    await manager.StopAsync(replacement.SessionId);
}

static async Task CleanupFailureRetainsReservation()
{
    var signals = new FakeSignalSourceFactory
    {
        NextStopException = new InvalidOperationException("synthetic stop failure"),
        NextDisposeException = new InvalidOperationException("synthetic disposal failure")
    };
    await using var manager = new UiObservationSessionManager(
        new FakeSnapshotSource(),
        signals,
        new FakeWindowProbe(),
        new SnapshotDiffer());

    var status = await manager.StartAsync(Request(42));
    var failedCleanupSource = signals.Last;
    await manager.StopAsync(status.SessionId);
    Assert(failedCleanupSource.StopCount == 1,
        "cleanup did not attempt signal-source stop exactly once");
    Assert(failedCleanupSource.DisposeCount == 1,
        "failed signal-source stop did not attempt mandatory disposal exactly once");
    await AssertThrowsAsync<UiObservationConflictException>(() => manager.StartAsync(Request(42)));
    Assert(manager.List().Any(item => item.SessionId == status.SessionId),
        "stop-and-dispose-failed session was pruned and released its exact handle");
}

static async Task DisposedManagersRejectNewSessions()
{
    var manager = new UiObservationSessionManager(
        new FakeSnapshotSource(),
        new FakeSignalSourceFactory(),
        new FakeWindowProbe(),
        new SnapshotDiffer());
    await manager.DisposeAsync();
    await AssertThrowsAsync<ObjectDisposedException>(() => manager.StartAsync(Request(42)));
}

static UiObservationStartRequest Request(long handle) => new(
    handle,
    DebounceMs: 25,
    CaptureTimeoutMs: 1000,
    JournalCapacity: 64,
    SnapshotCapacity: 8,
    SignalCapacity: 32,
    MaxConsecutiveFailures: 3,
    SchemaVersion: AgentAccessObservationVersion.Schema);

static UiObservationEvent Event(long sequence, string? snapshotId = null) => new(
    sequence,
    "obs_test",
    DateTimeOffset.UtcNow,
    UiObservationEventKind.SnapshotCaptured,
    UiObservationSessionState.Running,
    [UiObservationSignalKind.PropertyChanged],
    snapshotId,
    null,
    EmptyMetrics());

static UiObservationMetrics EmptyMetrics() => new(
    0,
    0,
    0,
    0,
    0,
    0,
    0,
    0,
    null,
    null,
    null,
    0,
    false);

static async Task WaitUntil(Func<bool> condition, int timeoutMs = 4000)
{
    var started = Stopwatch.StartNew();
    while (!condition())
    {
        if (started.ElapsedMilliseconds > timeoutMs)
        {
            throw new TimeoutException("condition was not reached before the test timeout");
        }

        await Task.Delay(10);
    }
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertThrows<TException>(Action action)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException($"Expected {typeof(TException).Name} was not thrown.");
}

static async Task AssertThrowsAsync<TException>(Func<Task> action)
    where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException($"Expected {typeof(TException).Name} was not thrown.");
}

internal sealed class TestHarness : IAsyncDisposable
{
    public TestHarness()
    {
        Manager = new UiObservationSessionManager(
            Snapshots,
            Signals,
            Probe,
            new SnapshotDiffer(),
            new UiObservationManagerOptions(MaximumSessions: 8, MaximumTerminalSessions: 8));
    }

    public FakeWindowProbe Probe { get; } = new();
    public FakeSnapshotSource Snapshots { get; } = new();
    public FakeSignalSourceFactory Signals { get; } = new();
    public UiObservationSessionManager Manager { get; }

    public UiObservationSessionStatus Status(string sessionId) =>
        Manager.GetStatus(sessionId)
        ?? throw new InvalidOperationException("session disappeared unexpectedly");

    public ValueTask DisposeAsync() => Manager.DisposeAsync();
}

internal sealed class FakeWindowProbe : IUiObservationWindowProbe
{
    private readonly object _gate = new();
    private readonly Dictionary<long, bool> _states = new();

    public bool IsWindowAlive(long nativeWindowHandle)
    {
        lock (_gate)
        {
            return !_states.TryGetValue(nativeWindowHandle, out var alive) || alive;
        }
    }

    public void SetAlive(long nativeWindowHandle, bool alive)
    {
        lock (_gate)
        {
            _states[nativeWindowHandle] = alive;
        }
    }
}

internal sealed class FakeSignalSourceFactory : IUiObservationSignalSourceFactory
{
    public Task? NextStartGate { get; set; }
    public Exception? NextStartException { get; set; }
    public Task? NextStopGate { get; set; }
    public Exception? NextStopException { get; set; }
    public Exception? NextDisposeException { get; set; }
    public FakeSignalSource Last { get; private set; } = null!;

    public IUiObservationSignalSource Create()
    {
        Last = new FakeSignalSource
        {
            StartGate = NextStartGate,
            StartException = NextStartException,
            StopGate = NextStopGate,
            StopException = NextStopException,
            DisposeException = NextDisposeException
        };
        NextStartGate = null;
        NextStartException = null;
        NextStopGate = null;
        NextStopException = null;
        NextDisposeException = null;
        return Last;
    }
}

internal sealed class FakeSignalSource : IUiObservationSignalSource
{
    private Func<UiObservationSignal, ValueTask>? _sink;

    public int StartCount { get; private set; }
    public int StopCount { get; private set; }
    public int StopCompletedCount { get; private set; }
    public int DisposeCount { get; private set; }
    public Task? StartGate { get; init; }
    public Exception? StartException { get; init; }
    public Task? StopGate { get; init; }
    public Exception? StopException { get; init; }
    public Exception? DisposeException { get; init; }

    public async Task StartAsync(
        long nativeWindowHandle,
        Func<UiObservationSignal, ValueTask> signalSink,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StartCount++;
        _sink = signalSink;
        if (StartGate is not null)
        {
            await StartGate.ConfigureAwait(false);
        }

        if (StartException is not null)
        {
            throw StartException;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        StopCount++;
        _sink = null;
        try
        {
            if (StopGate is not null)
            {
                await StopGate.ConfigureAwait(false);
            }

            if (StopException is not null)
            {
                throw StopException;
            }
        }
        finally
        {
            StopCompletedCount++;
        }
    }

    public ValueTask EmitAsync(
        UiObservationSignalKind kind,
        long droppedBefore = 0)
    {
        var sink = _sink;
        return sink is null
            ? ValueTask.CompletedTask
            : sink(new UiObservationSignal(
                kind,
                DateTimeOffset.UtcNow,
                DroppedBefore: droppedBefore));
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        _sink = null;
        return DisposeException is null
            ? ValueTask.CompletedTask
            : new ValueTask(Task.FromException(DisposeException));
    }
}

internal sealed class FakeSnapshotSource : IUiObservationSnapshotSource
{
    private int _attempts;
    private int _activeCaptures;

    public Func<int, CancellationToken, Task<UiSnapshot>> Behavior { get; set; } =
        (attempt, _) => Task.FromResult(CreateSnapshot(attempt, 42));

    public int CaptureCount => Volatile.Read(ref _attempts);
    public int ActiveCaptures => Volatile.Read(ref _activeCaptures);
    public UiCaptureBounds? LastBounds { get; private set; }

    public async Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default)
        => await CaptureObservationWindowAsync(
            nativeWindowHandle,
            new UiCaptureBounds(),
            cancellationToken);

    public async Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        UiCaptureBounds bounds,
        CancellationToken cancellationToken = default)
    {
        LastBounds = bounds;
        var attempt = Interlocked.Increment(ref _attempts);
        Interlocked.Increment(ref _activeCaptures);
        try
        {
            return await Behavior(attempt, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCaptures);
        }
    }

    public static UiSnapshot CreateSnapshot(
        int attempt,
        long handle,
        int processId = 123)
    {
        var elementId = $"ui_{attempt:D4}";
        var element = new UiElement(
            elementId,
            null,
            "window",
            "Synthetic target",
            null,
            "Root",
            "Window",
            "Synthetic",
            "window",
            new UiBounds(0, 0, 640, 480),
            new UiElementState(
                Enabled: true,
                Offscreen: false,
                Focused: attempt % 2 == 0,
                KeyboardFocusable: true,
                Password: false,
                ReadOnly: false),
            Array.Empty<string>(),
            Array.Empty<UiActionKind>(),
            Array.Empty<string>(),
            0,
            processId,
            handle,
            new[] { 1, attempt },
            $"fingerprint:{attempt}");
        return new UiSnapshot(
            $"snap_{attempt:D3}",
            DateTimeOffset.UtcNow,
            new UiWindow(
                elementId,
                "Synthetic target",
                processId,
                "synthetic",
                handle),
            element.State.Focused ? elementId : null,
            new[] { element },
            Truncated: false,
            MaxDepth: 12,
            MaxElements: 1200);
    }
}

internal sealed class BlockingSnapshotSource : IUiObservationSnapshotSource
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default)
    {
        Entered.TrySetResult();
        Release.Task.GetAwaiter().GetResult();
        return Task.FromResult(FakeSnapshotSource.CreateSnapshot(1, nativeWindowHandle));
    }
}
