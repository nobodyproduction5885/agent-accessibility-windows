using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using AgentAccess.Core;
using AgentAccess.Observation;
using AgentAccess.Provider.Client;
using AgentAccess.Provider.Protocol;
using AgentAccess.Provider.Supervisor;
using AgentAccess.State;
using AgentAccess.Windows;

if (args.FirstOrDefault() == "--action-parent-loss-host")
{
    await ActionWorkerSecurityTests.RunParentHostAsync(args[1]);
    return;
}
if (args.FirstOrDefault() == "--action-worker-only")
{
    await ActionWorkerSecurityTests.RunAsync();
    return;
}

if (args.FirstOrDefault() == "--redaction-probe")
{
    await BackgroundProviderRedaction.RunChildAsync(args[1]);
    return;
}

if (args.FirstOrDefault() == "--parent-loss-host")
{
    await RunParentLossHostAsync(args);
    return;
}

var workerPath = args.FirstOrDefault()
    ?? Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..",
        "..",
        "..",
        "..",
        "AgentAccess.Provider.FaultTarget",
        "bin",
        "Release",
        "net10.0-windows",
        ProviderWorkerLocator.WorkerFileName));
workerPath = ProviderWorkerLocator.Validate(
    workerPath,
    requireApplicationDirectory: false);
var isolatedWorkerOutputPath = Path.GetFullPath(Path.Combine(
    AppContext.BaseDirectory,
    "..",
    "..",
    "..",
    "..",
    "AgentAccess.Provider.Worker",
    "bin",
    "Release",
    "net10.0-windows"));
var isolatedWorkerPath = Path.Combine(
    isolatedWorkerOutputPath,
    ProviderWorkerLocator.WorkerFileName);
var isolatedWorkerAssemblyPath = Path.Combine(
    isolatedWorkerOutputPath,
    "AgentAccess.Provider.Worker.dll");

var tests = new (string Name, Func<Task> Run)[]
{
    ("action worker bad-correlation preflight", ActionWorkerSecurityTests.RunPreflightAsync),
    ("one-shot action worker process security", ActionWorkerSecurityTests.RunAsync),
    ("native only Value diagnostic", () =>
        BackgroundActionAcceptance.ProbeAsync(workerPath, "nativepure", null)),
    ("background action disables UIA automatic focus", () =>
        BackgroundActionAcceptance.ProbeAsync(workerPath, "nativeautofocus", null)),
    ("background value preserves unrelated foreground", () =>
        BackgroundActionAcceptance.ValueAsync(isolatedWorkerPath)),
    ("background range value preserves unrelated foreground", () =>
        BackgroundActionAcceptance.RangeAsync(isolatedWorkerPath)),
    ("background invoke preserves unrelated foreground", () =>
        BackgroundActionAcceptance.InvokeAsync(isolatedWorkerPath)),
    ("background toggle select expand and scroll preserve foreground", () =>
        BackgroundActionAcceptance.FamiliesAsync(isolatedWorkerPath)),
    ("background action rejects replaced target identity", () =>
        BackgroundActionAcceptance.IdentitiesAsync(workerPath)),
    ("background action bounds scroll ancestry", () =>
        BackgroundActionAcceptance.AncestryAsync(workerPath)),
    ("foreground change faults action authority", () =>
        BackgroundActionAcceptance.ProbeAsync(workerPath, "nativeforeground", "FOREGROUND_CHANGED")),
    ("background action preserves pointer position", BackgroundActionAcceptance.PointerAsync),
    ("background action redacts provider failures", () =>
        BackgroundProviderRedaction.VerifyAsync(workerPath)),
    ("background dispatched unverified mutation revokes authority", () =>
        BackgroundActionAcceptance.ProbeAsync(workerPath, "nativeunknown", "ACTION_OUTCOME_UNKNOWN")),
    ("ping response does not refresh heartbeat", PingDoesNotRefreshHeartbeatAsync),
    ("valid heartbeat refreshes liveness", ValidHeartbeatRefreshesAsync),
    ("heartbeat generation identity rejected", () =>
        InvalidHeartbeatIdentityAsync(wrongGeneration: true)),
    ("heartbeat worker identity rejected", () =>
        InvalidHeartbeatIdentityAsync(wrongGeneration: false)),
    ("heartbeat payload required", HeartbeatPayloadRequiredAsync),
    ("handshake identity is exact", HandshakeIdentityIsExactAsync),
    ("worker rejects wrong supervisor process identity", () =>
        WorkerReadyIdentityIsExactAsync(
            isolatedWorkerPath,
            isolatedWorkerAssemblyPath,
            wrongParentProcessId: true)),
    ("worker rejects wrong supervisor product identity", () =>
        WorkerReadyIdentityIsExactAsync(
            isolatedWorkerPath,
            isolatedWorkerAssemblyPath,
            wrongParentProcessId: false)),
    ("pre-handshake message is rejected", PreHandshakeMessageRejectedAsync),
    ("immediate post-ready heartbeat is accepted", ImmediateHeartbeatAfterReadyAsync),
    ("handshake ready write obeys deadline", HandshakeReadyWriteIsBoundedAsync),
    ("request write obeys deadline", RequestWriteIsBoundedAsync),
    ("partial request write fails transport closed", PartialRequestWriteFailsClosedAsync),
    ("invalid request timeouts do not leak pending entries", InvalidRequestTimeoutsPreserveTransportAsync),
    ("cancelled write waiter preserves transport", CancelledWriteWaiterPreservesTransportAsync),
    ("pre-cancelled requests do not consume tombstones", PreCancelledRequestsPreserveTransportAsync),
    ("send after reader failure preserves terminal code", SendAfterReaderFailureAsync),
    ("wrong-operation error is rejected", WrongOperationErrorRejectedAsync),
    ("unsolicited shutdown is rejected", UnsolicitedShutdownRejectedAsync),
    ("cancelled request late response is discarded", CancelledRequestLateResponseAsync),
    ("expired cancelled response fails closed", ExpiredCancelledResponseFailsClosedAsync),
    ("cancelled request tombstones remain bounded", CancelledRequestTombstonesAreBoundedAsync),
    ("cancelled read request preserves generation", () =>
        CancelledReadPreservesGenerationAsync(workerPath)),
    ("event queue drops remain bounded", EventQueueDropsRemainBoundedAsync),
    ("hung event handler is quarantined", HungEventHandlerIsQuarantinedAsync),
    ("synchronous event handler is quarantined", SynchronousEventHandlerIsQuarantinedAsync),
    ("event abort preserves one failure for pending requests", EventAbortPreservesPendingFailureAsync),
    ("worker cannot forge provider generation loss", ForgedProviderGenerationLossRejectedAsync),
    ("observation response session identity is exact", ObservationResponseSessionIdentityIsExactAsync),
    ("observation payload operation identity is exact", ObservationPayloadOperationIdentityIsExactAsync),
    ("same-session observation lifecycle cannot cross", ObservationLifecycleOrderingIsExactAsync),
    ("normal handshake and request", () => ExpectReadyAsync(workerPath)),
    ("window list nested payload is non-null", () => ExpectFaultAsync(
        workerPath,
        "nullwindowlist",
        "PROVIDER_WINDOW_LIST_INVALID")),
    ("capture bounds reach worker request", () => ExpectCaptureBoundsAsync(workerPath)),
    ("capture snapshot nested payload is non-null", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "nullsnapshot",
            "PROVIDER_CAPTURE_RESPONSE_INVALID")),
    ("capture diagnostics nested payload is non-null", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "nullcapturediagnostics",
            "PROVIDER_CAPTURE_RESPONSE_INVALID")),
    ("capture nested graph is complete", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "nullsnapshotwindow",
            "PROVIDER_CAPTURE_RESPONSE_INVALID")),
    ("capture graph references are consistent", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "danglingsnapshotgraph",
            "PROVIDER_CAPTURE_GRAPH_INVALID")),
    ("capture root identity matches window", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "mismatchedrootidentity",
            "PROVIDER_CAPTURE_GRAPH_INVALID")),
    ("capture focus identity is consistent", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "mismatchedfocusidentity",
            "PROVIDER_CAPTURE_GRAPH_INVALID")),
    ("transient focus flags are canonicalized", FocusFlagsAreCanonicalizedAsync),
    ("capture snapshot schema is exact", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "wrongsnapshotschema",
            "PROVIDER_SNAPSHOT_SCHEMA_MISMATCH")),
    ("capture content respects requested bounds", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "capturecontentoverflow",
            "PROVIDER_CAPTURE_CONTENT_BOUNDS_EXCEEDED")),
    ("capture never exposes password values", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "passwordvalue",
            "PROVIDER_PASSWORD_VALUE_EXPOSED")),
    ("capture window identity is exact", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "wrongcapturehandle",
            "PROVIDER_CAPTURE_WINDOW_MISMATCH")),
    ("capture traversal bounds are exact", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "mismatchedcapturebounds",
            "PROVIDER_CAPTURE_BOUNDS_MISMATCH")),
    ("capture diagnostics match snapshot", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "mismatchedcapturediagnostics",
            "PROVIDER_CAPTURE_DIAGNOSTICS_MISMATCH")),
    ("capture duration diagnostics are nonnegative", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "negativecaptureduration",
            "PROVIDER_CAPTURE_DIAGNOSTICS_INVALID")),
    ("capture failure diagnostics use a valid code", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "invalidcapturefailurecode",
            "PROVIDER_CAPTURE_DIAGNOSTICS_INVALID")),
    ("capture failure diagnostics remain bounded", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "overlongcapturefailurecode",
            "PROVIDER_CAPTURE_DIAGNOSTICS_INVALID")),
    ("action capture requires registry token", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "missingregistrytoken",
            "PROVIDER_REGISTRY_TOKEN_INVALID")),
    ("action capture registry token is bounded", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "overlongregistrytoken",
            "PROVIDER_REGISTRY_TOKEN_INVALID")),
    ("observation capture forbids registry token", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "observationregistrytoken",
            "PROVIDER_REGISTRY_TOKEN_INVALID",
            observationCapture: true)),
    ("snapshot identifiers cannot be reused", () =>
        CaptureResponseIntegrityFailsAsync(
            workerPath,
            "duplicatesnapshot",
            "PROVIDER_SNAPSHOT_ID_REUSED",
            duplicateSnapshot: true)),
    ("evicted snapshot identifiers cannot be reused", () =>
        EvictedSnapshotIdentifierCannotBeReusedAsync(workerPath)),
    ("action snapshot result identity is exact", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "wrongactionsnapshot",
            "PROVIDER_ACTION_RESULT_MISMATCH")),
    ("action result nested payload is non-null", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "nullactionresult",
            "PROVIDER_ACTION_RESULT_MISMATCH")),
    ("action element result identity is exact", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "wrongactionelement",
            "PROVIDER_ACTION_RESULT_MISMATCH")),
    ("action kind result identity is exact", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "wrongactionkind",
            "PROVIDER_ACTION_RESULT_MISMATCH")),
    ("action result message is non-null and bounded", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "nullactionmessage",
            "PROVIDER_ACTION_RESULT_INVALID")),
    ("successful action cannot carry an error code", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "actionerroronsuccess",
            "PROVIDER_ACTION_RESULT_INVALID")),
    ("failed action requires an error code", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "missingactionerror",
            "PROVIDER_ACTION_RESULT_INVALID")),
    ("action registry invalidation is acknowledged", () =>
        ActionResponseIntegrityFailsAsync(
            workerPath,
            "missingregistryinvalidation",
            "PROVIDER_REGISTRY_INVALIDATION_MISSING")),
    ("registry mirror follows provider lifecycle", () =>
        RegistryMirrorLifecycleAsync(workerPath)),
    ("unknown action outcome invalidates and recovers generation", () =>
        ActionUnknownOutcomeIsContainedAsync(workerPath)),
    ("recoverable startup failures exhaust bounded budget", () =>
        StartupFailuresExhaustBudgetAsync(workerPath)),
    ("package identity health clears on restart verification failure", () =>
        PackageIdentityClearsOnRestartFailureAsync(workerPath)),
    ("blocking package verification cannot block stop", () =>
        BlockingPackageVerificationCannotBlockStopAsync(workerPath)),
    ("unsupported protocol is stable and nonrestartable", () =>
        UnsupportedProtocolIsStableAsync(workerPath)),
    ("one generation failure consumes one restart and backoff", () =>
        GenerationFailureConsumesOneRestartAsync(workerPath)),
    ("real observation generation loss is terminal and recoverable", () =>
        ProviderObservationGenerationLossAsync(workerPath)),
    ("synchronous generation-loss sink is bounded", () =>
        SynchronousGenerationLossSinkIsBoundedAsync(workerPath)),
    ("observation start during recovery binds replacement generation", () =>
        ObservationStartDuringRecoveryAsync(workerPath)),
    ("observation stop coordinates pending start", () =>
        ObservationStopCoordinatesPendingStartAsync(workerPath)),
    ("observation dispose coordinates pending start", () =>
        ObservationDisposeCoordinatesPendingStartAsync(workerPath)),
    ("observation source terminal state and stop retry are deterministic", () =>
        ObservationSourceTerminalAndRetryAsync(workerPath)),
    ("rejected observation stop fails generation closed", () =>
        RejectedObservationStopFailsClosedAsync(workerPath)),
    ("rejected observation stop releases manager reservation", () =>
        RejectedObservationStopReleasesReservationAsync(workerPath)),
    ("observation capacity is atomic and local", () =>
        ObservationCapacityIsAtomicAsync(workerPath)),
    ("cancelled stop still physically terminates worker", () =>
        CancelledStopTerminatesAsync(workerPath)),
    ("concurrent dispose callers join physical shutdown", () =>
        ConcurrentDisposeJoinsShutdownAsync(workerPath)),
    ("parent loss kills hung worker through job boundary", () =>
        ParentLossKillsHungWorkerAsync(workerPath)),
    ("delayed handshake is terminated", () => ExpectFaultAsync(
        workerPath, "delayedhandshake", "PROVIDER_HANDSHAKE_TIMEOUT")),
    ("unsupported protocol fails closed", () => ExpectFaultAsync(
        workerPath, "unsupportedprotocol", "PROVIDER_HANDSHAKE_PROTOCOL_MISMATCH")),
    ("clean early exit fails closed", () => ExpectFaultAsync(
        workerPath, "cleanexit", "PROVIDER_PROCESS_EXITED")),
    ("post-connect early exit retains process cause", () => ExpectFaultAsync(
        workerPath, "exitafterconnect", "PROVIDER_PROCESS_EXITED")),
    ("delayed response is terminated", () => ExpectFaultAsync(
        workerPath, "delayedresponse", "PROVIDER_REQUEST_TIMEOUT")),
    ("hung response is terminated", () => ExpectFaultAsync(
        workerPath, "hang", "PROVIDER_REQUEST_TIMEOUT")),
    ("worker crash is contained", () => ExpectFaultAsync(
        workerPath,
        "crash",
        "PROVIDER_PROCESS_EXITED",
        assertInitiatingFailureCode: true)),
    ("malformed frame is rejected", () => ExpectFaultAsync(
        workerPath,
        "malformedframe",
        "PROVIDER_FRAME_MAGIC_INVALID",
        assertInitiatingFailureCode: true)),
    ("oversized frame is rejected", () => ExpectFaultAsync(
        workerPath, "oversizedframe", "PROVIDER_FRAME_LENGTH_INVALID")),
    ("wrong request id is rejected", () => ExpectFaultAsync(
        workerPath, "wrongrequestid", "PROVIDER_RESPONSE_UNEXPECTED")),
    ("stale generation is rejected", () => ExpectFaultAsync(
        workerPath, "stalegeneration", "PROVIDER_GENERATION_MISMATCH")),
    ("duplicate response terminates generation", () => ExpectDuplicateResponseAsync(workerPath)),
    ("partial frame is rejected", () => ExpectFaultAsync(
        workerPath, "partialresponse", "PROVIDER_FRAME_TRUNCATED")),
    ("malformed observation event is rejected", () => ExpectFaultAsync(
        workerPath, "malformedevent", "PROVIDER_PAYLOAD_INVALID")),
    ("invalid event drop count is rejected", () => ExpectFaultAsync(
        workerPath, "invaliddropevent", "PROVIDER_EVENT_DROPPED_COUNT_INVALID")),
    ("null observation signal is rejected", () => ExpectFaultAsync(
        workerPath, "nulleventsignal", "PROVIDER_EVENT_SIGNAL_INVALID")),
    ("missing heartbeat physically terminates generation", () => ExpectHeartbeatLossAsync(workerPath)),
    ("heartbeat deadline bounds a hung ping", () => HungPingCannotDelayHeartbeatLossAsync(workerPath)),
    ("event flood remains bounded", () => ExpectReadyAsync(workerPath, "eventflood"))
};
var testFilter = Environment.GetEnvironmentVariable(
    "AGENTACCESS_PROVIDER_TEST_FILTER");
var selectedTests = string.IsNullOrWhiteSpace(testFilter)
    ? tests
    : tests.Where(test => test.Name.Contains(
        testFilter,
        StringComparison.OrdinalIgnoreCase)).ToArray();

var failures = new List<string>();
foreach (var test in selectedTests)
{
    try
    {
        await test.Run().WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures.Add($"{test.Name}: {ex.Message}");
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

await BackgroundActionAcceptance.DisposeAsync();
Environment.SetEnvironmentVariable(
    "AGENTACCESS_PROVIDER_FAULT_MODE",
    null);
Console.WriteLine(
    $"Provider runtime self-tests: {selectedTests.Length - failures.Count}/{selectedTests.Length} passed");
if (failures.Count != 0)
{
    Environment.ExitCode = 1;
}

static Task FocusFlagsAreCanonicalizedAsync()
{
    var authoritative = new List<UiElement>
    {
        FocusElement("first", 1, focused: true),
        FocusElement("second", 2, focused: true)
    };
    var authoritativeId = UiaSnapshotSource.CanonicalizeFocusForSnapshot(
        authoritative,
        authoritativeFocusRead: true,
        [2]);
    Equal("second", authoritativeId);
    False(authoritative[0].State.Focused);
    True(authoritative[1].State.Focused);

    var fallback = new List<UiElement>
    {
        FocusElement("first", 1, focused: true),
        FocusElement("second", 2, focused: true)
    };
    var fallbackId = UiaSnapshotSource.CanonicalizeFocusForSnapshot(
        fallback,
        authoritativeFocusRead: false,
        []);
    Equal("first", fallbackId);
    True(fallback[0].State.Focused);
    False(fallback[1].State.Focused);

    var outsideTarget = new List<UiElement>
    {
        FocusElement("first", 1, focused: true),
        FocusElement("second", 2, focused: false)
    };
    var outsideTargetId = UiaSnapshotSource.CanonicalizeFocusForSnapshot(
        outsideTarget,
        authoritativeFocusRead: true,
        [3]);
    Equal<string?>(null, outsideTargetId);
    False(outsideTarget[0].State.Focused);
    False(outsideTarget[1].State.Focused);
    return Task.CompletedTask;
}

static UiElement FocusElement(
    string id,
    int runtimeId,
    bool focused) =>
    new(
        id,
        ParentId: null,
        Role: "button",
        Name: string.Empty,
        Value: null,
        AutomationId: id,
        ClassName: string.Empty,
        FrameworkId: "test",
        LocalizedControlType: "button",
        new UiBounds(0, 0, 1, 1),
        new UiElementState(
            Enabled: true,
            Offscreen: false,
            Focused: focused,
            KeyboardFocusable: true,
            Password: false,
            ReadOnly: false),
        SupportedPatterns: Array.Empty<string>(),
        SupportedActions: Array.Empty<UiActionKind>(),
        Children: Array.Empty<string>(),
        Depth: 0,
        ProcessId: 1,
        NativeWindowHandle: 1,
        RuntimeId: new[] { runtimeId },
        Fingerprint: id);

static async Task ExpectReadyAsync(
    string workerPath,
    string mode = "normal")
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        mode);
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath));
    var windows = await supervisor.ListWindowsAsync();
    Equal(0, windows.Count);
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
    True(supervisor.Health.Generation > 0);
    True(supervisor.Health.WorkerProcessId is > 0);
    await supervisor.StopAsync();
    Equal(ProviderSupervisorState.Stopped, supervisor.Health.State);
}

static async Task ExpectCaptureBoundsAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            CaptureMaxDepth = 3,
            CaptureMaxElements = 25,
            CaptureMaxValueLength = 7
        });
    var snapshot = await supervisor.CaptureWindowAsync(42);
    Equal(3, snapshot.MaxDepth);
    Equal(25, snapshot.MaxElements);
    Equal("7", snapshot.Elements.Single().Value);
    Equal(42L, snapshot.Window.NativeWindowHandle);
}

static async Task CaptureResponseIntegrityFailsAsync(
    string workerPath,
    string mode,
    string expectedFailureCode,
    bool duplicateSnapshot = false,
    bool observationCapture = false)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        mode);
    var mirror = new FakeRegistryMirror();
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath),
        registryMirror: mirror);
    _ = await supervisor.ListWindowsAsync();
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "The capture-correlation test did not observe a worker process ID.");

    if (duplicateSnapshot)
    {
        _ = await supervisor.CaptureWindowAsync(42);
        True(supervisor.CurrentSnapshotId is not null);
        True(mirror.CurrentSnapshotId is not null);
    }

    await ExpectSupervisorFailureAsync(
        duplicateSnapshot
            ? supervisor.CaptureObservationWindowAsync(42)
            : observationCapture
                ? supervisor.CaptureObservationWindowAsync(42)
                : supervisor.CaptureWindowAsync(42),
        expectedFailureCode);
    Equal(ProviderSupervisorState.Faulted, supervisor.Health.State);
    Equal(expectedFailureCode, supervisor.Health.LastFailureCode);
    Equal(1L, supervisor.Health.Generation);
    Equal(0, supervisor.Health.RestartCount);
    Equal<string?>(null, supervisor.CurrentSnapshotId);
    Equal<string?>(null, mirror.CurrentSnapshotId);
    Equal(0, supervisor.Count);
    await WaitUntilAsync(
        () => !IsProcessAlive(workerProcessId),
        TimeSpan.FromSeconds(5));
}

static async Task ActionResponseIntegrityFailsAsync(
    string workerPath,
    string mode,
    string expectedFailureCode)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        mode);
    var mirror = new FakeRegistryMirror();
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath),
        registryMirror: mirror);
    var snapshot = await supervisor.CaptureWindowAsync(42);
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "The action-correlation test did not observe a worker process ID.");

    await ExpectSupervisorFailureAsync(
        supervisor.ExecuteAsync(new UiActionRequest(
            snapshot.Id,
            "fault-root",
            UiActionKind.Invoke)),
        expectedFailureCode);
    Equal(ProviderSupervisorState.Faulted, supervisor.Health.State);
    Equal(expectedFailureCode, supervisor.Health.LastFailureCode);
    Equal(1L, supervisor.Health.Generation);
    Equal(0, supervisor.Health.RestartCount);
    Equal<string?>(null, supervisor.CurrentSnapshotId);
    Equal<string?>(null, mirror.CurrentSnapshotId);
    Equal(0, supervisor.Count);
    await WaitUntilAsync(
        () => !IsProcessAlive(workerProcessId),
        TimeSpan.FromSeconds(5));
}

static async Task EvictedSnapshotIdentifierCannotBeReusedAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "reusesnapshotaftereviction");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath));
    for (var index = 0; index < 201; index++)
    {
        _ = await supervisor.CaptureObservationWindowAsync(42);
    }

    await ExpectSupervisorFailureAsync(
        supervisor.CaptureObservationWindowAsync(42),
        "PROVIDER_SNAPSHOT_ID_REUSED");
    Equal(ProviderSupervisorState.Faulted, supervisor.Health.State);
    Equal("PROVIDER_SNAPSHOT_ID_REUSED", supervisor.Health.LastFailureCode);
    Equal<string?>(null, supervisor.CurrentSnapshotId);
}

static async Task RegistryMirrorLifecycleAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    var mirror = new FakeRegistryMirror();
    await using (var supervisor = new ProviderSupervisor(
        Options(workerPath),
        registryMirror: mirror))
    {
        var firstActionSnapshot = await supervisor.CaptureWindowAsync(42);
        Equal(firstActionSnapshot.Id, supervisor.CurrentSnapshotId);
        True(supervisor.TryGetSnapshotMetadata(
            firstActionSnapshot.Id,
            out var firstActionMetadata));
        True(firstActionMetadata!.ActionCapable);
        True(!string.IsNullOrWhiteSpace(firstActionMetadata.RegistryToken));

        var actionSnapshot = await supervisor.CaptureWindowAsync(42);
        Equal(actionSnapshot.Id, supervisor.CurrentSnapshotId);
        Equal(actionSnapshot.Id, mirror.CurrentSnapshotId);
        Equal(1, mirror.Count);
        True(supervisor.TryGetSnapshotMetadata(
            firstActionSnapshot.Id,
            out firstActionMetadata));
        False(firstActionMetadata!.ActionCapable);
        Equal<string?>(null, firstActionMetadata.RegistryToken);

        UiSnapshot? observationSnapshot = null;
        for (var index = 0; index < 205; index++)
        {
            observationSnapshot =
                await supervisor.CaptureObservationWindowAsync(42);
        }

        True(observationSnapshot is not null);
        Equal(actionSnapshot.Id, supervisor.CurrentSnapshotId);
        Equal(actionSnapshot.Id, mirror.CurrentSnapshotId);
        Equal(1, supervisor.Count);

        var action = await supervisor.ExecuteAsync(new UiActionRequest(
            actionSnapshot.Id,
            "fault-root",
            UiActionKind.Invoke));
        True(action.Succeeded);
        Equal<string?>(null, supervisor.CurrentSnapshotId);
        Equal<string?>(null, mirror.CurrentSnapshotId);
        True(supervisor.TryGetSnapshotMetadata(
            actionSnapshot.Id,
            out var attemptedActionMetadata));
        False(attemptedActionMetadata!.ActionCapable);
        Equal<string?>(null, attemptedActionMetadata.RegistryToken);

        var replacementSnapshot = await supervisor.CaptureWindowAsync(42);
        True(mirror.CurrentSnapshotId is not null);
        var staleAction = await supervisor.ExecuteAsync(
            new UiActionRequest(
                $"{replacementSnapshot.Id}-stale",
                "fault-root",
                UiActionKind.Invoke));
        False(staleAction.Succeeded);
        Equal("PROVIDER_GENERATION_STALE", staleAction.ErrorCode);
        Equal<string?>(null, supervisor.CurrentSnapshotId);
        Equal<string?>(null, mirror.CurrentSnapshotId);
        True(supervisor.TryGetSnapshotMetadata(
            replacementSnapshot.Id,
            out var staleAttemptMetadata));
        False(staleAttemptMetadata!.ActionCapable);
        Equal<string?>(null, staleAttemptMetadata.RegistryToken);

        _ = await supervisor.CaptureWindowAsync(42);
        await supervisor.StopAsync();
        Equal<string?>(null, mirror.CurrentSnapshotId);
    }

    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    var throwingMirror = new FakeRegistryMirror
    {
        ThrowOnPublish = true
    };
    await using (var mirrorFailureSupervisor = new ProviderSupervisor(
        Options(workerPath),
        registryMirror: throwingMirror))
    {
        await ExpectSupervisorFailureAsync(
            mirrorFailureSupervisor.CaptureWindowAsync(42),
            "PROVIDER_REGISTRY_MIRROR_FAILED");
        Equal<string?>(null, mirrorFailureSupervisor.CurrentSnapshotId);
        Equal<string?>(null, throwingMirror.CurrentSnapshotId);
        Equal(0, mirrorFailureSupervisor.Count);
        Equal(ProviderSupervisorState.Ready,
            mirrorFailureSupervisor.Health.State);
    }

    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "exitaftercapture");
    var failureMirror = new FakeRegistryMirror();
    await using var failedSupervisor = new ProviderSupervisor(
        Options(workerPath),
        registryMirror: failureMirror);
    _ = await failedSupervisor.CaptureWindowAsync(42);
    True(failureMirror.CurrentSnapshotId is not null);
    await WaitUntilAsync(
        () => failedSupervisor.Health.State
            is ProviderSupervisorState.Faulted,
        TimeSpan.FromSeconds(5));
    Equal<string?>(null, failedSupervisor.CurrentSnapshotId);
    Equal<string?>(null, failureMirror.CurrentSnapshotId);
}

static async Task ActionUnknownOutcomeIsContainedAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "actionunknownoutcome");
    var mirror = new FakeRegistryMirror();
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            MaximumRestarts = 1,
            MinimumRestartBackoff = TimeSpan.Zero,
            MaximumRestartBackoff = TimeSpan.Zero
        },
        registryMirror: mirror);
    var initial = await supervisor.CaptureWindowAsync(42);
    var initialGeneration = supervisor.Health.Generation;
    await ExpectSupervisorFailureAsync(
        supervisor.ExecuteAsync(new UiActionRequest(
            initial.Id,
            "fault-root",
            UiActionKind.Invoke)),
        "PROVIDER_PROCESS_EXITED");
    Equal<string?>(null, supervisor.CurrentSnapshotId);
    Equal<string?>(null, mirror.CurrentSnapshotId);
    True(supervisor.TryGetSnapshotMetadata(
        initial.Id,
        out var initialMetadata));
    False(initialMetadata!.ActionCapable);
    Equal<string?>(null, initialMetadata.RegistryToken);

    var recovered = await supervisor.CaptureWindowAsync(42);
    True(supervisor.Health.Generation > initialGeneration);
    Equal(1, supervisor.Health.RestartCount);
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
    Equal(recovered.Id, supervisor.CurrentSnapshotId);
    Equal(recovered.Id, mirror.CurrentSnapshotId);
}

static async Task StartupFailuresExhaustBudgetAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "cleanexit");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            StartupTimeout = TimeSpan.FromMilliseconds(300),
            MaximumRestarts = 2,
            MinimumRestartBackoff = TimeSpan.FromMilliseconds(10),
            MaximumRestartBackoff = TimeSpan.FromMilliseconds(20)
        });
    var request = supervisor.ListWindowsAsync();
    var processIds = new HashSet<int>();
    var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
    while (!request.IsCompleted && DateTimeOffset.UtcNow < deadline)
    {
        if (supervisor.Health.WorkerProcessId is int processId)
        {
            processIds.Add(processId);
        }

        await Task.Delay(10);
    }

    await ExpectSupervisorFailureAsync(
        request,
        "PROVIDER_PROCESS_EXITED");
    var health = supervisor.Health;
    Equal(ProviderSupervisorState.Faulted, health.State);
    Equal(3L, health.Generation);
    Equal(2, health.RestartCount);
    Equal(0, health.RestartBudgetRemaining);
    Equal("PROVIDER_PROCESS_EXITED", health.LastFailureCode);
    Equal(3, processIds.Count);
    foreach (var processId in processIds)
    {
        False(IsProcessAlive(processId));
    }

    await ExpectSupervisorFailureAsync(
        supervisor.ListWindowsAsync(),
        "PROVIDER_PROCESS_EXITED");
    Equal(3L, supervisor.Health.Generation);
    Equal(2, supervisor.Health.RestartCount);
}

static async Task UnsupportedProtocolIsStableAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "unsupportedprotocol");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            MaximumRestarts = 3,
            MinimumRestartBackoff = TimeSpan.FromMilliseconds(10),
            MaximumRestartBackoff = TimeSpan.FromMilliseconds(20)
        });
    var request = supervisor.ListWindowsAsync();
    int? workerProcessId = null;
    while (!request.IsCompleted && workerProcessId is null)
    {
        workerProcessId = supervisor.Health.WorkerProcessId;
        await Task.Delay(10);
    }

    await ExpectSupervisorFailureAsync(
        request,
        "PROVIDER_HANDSHAKE_PROTOCOL_MISMATCH");
    var health = supervisor.Health;
    Equal(ProviderSupervisorState.Faulted, health.State);
    Equal(1L, health.Generation);
    Equal(0, health.RestartCount);
    Equal(3, health.RestartBudgetRemaining);
    Equal("PROVIDER_HANDSHAKE_PROTOCOL_MISMATCH", health.LastFailureCode);
    if (workerProcessId is int processId)
    {
        False(IsProcessAlive(processId));
    }

    await ExpectSupervisorFailureAsync(
        supervisor.ListWindowsAsync(),
        "PROVIDER_HANDSHAKE_PROTOCOL_MISMATCH");
    Equal(1L, supervisor.Health.Generation);
}

static async Task PackageIdentityClearsOnRestartFailureAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "crash");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            MaximumRestarts = 1,
            MinimumRestartBackoff = TimeSpan.Zero,
            MaximumRestartBackoff = TimeSpan.Zero
        },
        new FirstPassThenThrowPackageVerifier());
    await ExpectAnyFailureAsync(supervisor.ListWindowsAsync());
    var health = supervisor.Health;
    Equal(ProviderSupervisorState.Faulted, health.State);
    Equal("PROVIDER_PACKAGE_IDENTITY_INVALID", health.LastFailureCode);
    Equal(1L, health.Generation);
    Equal(1, health.RestartCount);
    False(health.PackageIdentityVerified);
    Equal<int?>(null, health.WorkerProcessId);
}

static async Task BlockingPackageVerificationCannotBlockStopAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "crash");
    using var verifier = new FirstPassThenBlockingPackageVerifier();
    try
    {
        await using var supervisor = new ProviderSupervisor(
            Options(workerPath) with
            {
                StartupTimeout = TimeSpan.FromSeconds(10),
                MaximumRestarts = 1,
                MinimumRestartBackoff = TimeSpan.Zero,
                MaximumRestartBackoff = TimeSpan.Zero
            },
            verifier);
        var request = supervisor.ListWindowsAsync();
        await verifier.SecondAttemptEntered.Task
            .WaitAsync(TimeSpan.FromSeconds(5));
        False(supervisor.Health.PackageIdentityVerified);
        await supervisor.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        verifier.Release();
        await ExpectAnyFailureAsync(request);
        Equal(ProviderSupervisorState.Stopped, supervisor.Health.State);
        False(supervisor.Health.PackageIdentityVerified);
    }
    finally
    {
        verifier.Release();
    }
}

static async Task GenerationFailureConsumesOneRestartAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "crash");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            MaximumRestarts = 1,
            MinimumRestartBackoff = TimeSpan.FromSeconds(1),
            MaximumRestartBackoff = TimeSpan.FromSeconds(1)
        });
    var firstRequest = supervisor.ListWindowsAsync();
    int? failedProcessId = null;
    var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
    while (supervisor.Health.State is not ProviderSupervisorState.Restarting)
    {
        failedProcessId ??= supervisor.Health.WorkerProcessId;
        if (DateTimeOffset.UtcNow >= deadline)
        {
            throw new TimeoutException(
                "The failed generation did not enter restart backoff.");
        }

        await Task.Delay(10);
    }

    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    var requestDuringBackoff = supervisor.ListWindowsAsync();
    await Task.Delay(200);
    False(requestDuringBackoff.IsCompleted);

    _ = await requestDuringBackoff;
    await ExpectAnyFailureAsync(firstRequest);
    var health = supervisor.Health;
    Equal(ProviderSupervisorState.Ready, health.State);
    Equal(2L, health.Generation);
    Equal(1, health.RestartCount);
    Equal(0, health.RestartBudgetRemaining);
    if (failedProcessId is int processId)
    {
        False(IsProcessAlive(processId));
    }
}

static async Task ProviderObservationGenerationLossAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "exitaftercapture");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            MaximumRestarts = 1,
            MinimumRestartBackoff = TimeSpan.FromMilliseconds(300),
            MaximumRestartBackoff = TimeSpan.FromMilliseconds(300),
            RequestTimeout = TimeSpan.FromSeconds(2)
        });
    await using var manager = new UiObservationSessionManager(
        supervisor,
        supervisor,
        supervisor,
        new SnapshotDiffer());
    var first = await manager.StartAsync(new UiObservationStartRequest(
        NativeWindowHandle: 42,
        DebounceMs: 25,
        CaptureTimeoutMs: 2000,
        JournalCapacity: 64,
        SnapshotCapacity: 4,
        SignalCapacity: 16,
        MaxConsecutiveFailures: 2));
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    var firstSnapshotId = first.LatestSnapshotId
        ?? throw new InvalidOperationException(
            "The direct-handle observation did not publish its initial snapshot.");
    await WaitUntilAsync(
        () => manager.GetStatus(first.SessionId)?.IsTerminal == true,
        TimeSpan.FromSeconds(5));
    var terminal = manager.GetStatus(first.SessionId)
        ?? throw new InvalidOperationException(
            "The terminal observation status was not retained.");
    Equal(
        "PROVIDER_GENERATION_LOST",
        terminal.TerminalErrorCode);
    var terminalEvents = manager.ReadEvents(
        first.SessionId,
        afterSequence: 0,
        limit: 64).Events;
    True(terminalEvents.Any(item =>
        item.Kind == UiObservationEventKind.ProviderGenerationLost
        && item.ErrorCode == "PROVIDER_GENERATION_LOST"));

    await WaitUntilAsync(
        () => supervisor.Health.State is ProviderSupervisorState.Ready
            && supervisor.Health.Generation == 2,
        TimeSpan.FromSeconds(5));
    await Task.Delay(100);
    var retained = manager.GetStatus(first.SessionId)
        ?? throw new InvalidOperationException(
            "The old terminal session was not retained.");
    Equal(firstSnapshotId, retained.LatestSnapshotId);
    Equal(
        "PROVIDER_GENERATION_LOST",
        retained.TerminalErrorCode);

    var replacement = await manager.StartAsync(
        new UiObservationStartRequest(
            NativeWindowHandle: 42,
            DebounceMs: 25,
            CaptureTimeoutMs: 2000,
            JournalCapacity: 64,
            SnapshotCapacity: 4,
            SignalCapacity: 16,
            MaxConsecutiveFailures: 2));
    Equal(UiObservationSessionState.Running, replacement.State);
    True(replacement.LatestSnapshotId?.StartsWith(
        "fault-observation-2-",
        StringComparison.Ordinal) == true);
    _ = await manager.StopAsync(replacement.SessionId);
}

static async Task SynchronousGenerationLossSinkIsBoundedAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "exitaftercapture");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath));
    using var releaseSink = new ManualResetEventSlim();
    var sinkEntered = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    await using var source = supervisor.Create();
    await source.StartAsync(
        42,
        signal =>
        {
            if (signal.Kind
                is UiObservationSignalKind.ProviderGenerationLost)
            {
                sinkEntered.TrySetResult();
                releaseSink.Wait();
            }

            return ValueTask.CompletedTask;
        });
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "The bounded generation-loss test did not observe a worker process ID.");

    var started = System.Diagnostics.Stopwatch.StartNew();
    _ = await supervisor.CaptureObservationWindowAsync(42);
    await sinkEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    await WaitUntilAsync(
        () => supervisor.Health.State
            is ProviderSupervisorState.Faulted,
        TimeSpan.FromSeconds(4));
    True(started.Elapsed < TimeSpan.FromSeconds(3));
    await WaitUntilAsync(
        () => !IsProcessAlive(workerProcessId),
        TimeSpan.FromSeconds(3));
    releaseSink.Set();
}

static async Task ObservationStartDuringRecoveryAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "exitaftercapture");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            MaximumRestarts = 1,
            MinimumRestartBackoff = TimeSpan.FromMilliseconds(600),
            MaximumRestartBackoff = TimeSpan.FromMilliseconds(600),
            RequestTimeout = TimeSpan.FromSeconds(2),
            HeartbeatTimeout = TimeSpan.FromSeconds(3)
        });
    var lostGenerationSignals = 0;
    await using var original = supervisor.Create();
    await original.StartAsync(
        42,
        signal =>
        {
            if (signal.Kind
                == UiObservationSignalKind.ProviderGenerationLost)
            {
                Interlocked.Increment(ref lostGenerationSignals);
            }

            return ValueTask.CompletedTask;
        });
    Equal(1, supervisor.Health.ActiveObservations);

    _ = await supervisor.CaptureObservationWindowAsync(42);
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    await WaitUntilAsync(
        () => supervisor.Health.State
            is ProviderSupervisorState.Restarting,
        TimeSpan.FromSeconds(5));
    Equal(0, supervisor.Health.ActiveObservations);
    Equal(1, Volatile.Read(ref lostGenerationSignals));

    var replacementLostSignals = 0;
    await using var replacement = supervisor.Create();
    var replacementStart = replacement.StartAsync(
        42,
        signal =>
        {
            if (signal.Kind
                == UiObservationSignalKind.ProviderGenerationLost)
            {
                Interlocked.Increment(ref replacementLostSignals);
            }

            return ValueTask.CompletedTask;
        });
    await Task.Delay(100);
    False(replacementStart.IsCompleted);
    Equal(0, supervisor.Health.ActiveObservations);

    await replacementStart;
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
    Equal(2L, supervisor.Health.Generation);
    Equal(1, supervisor.Health.ActiveObservations);
    Equal(0, Volatile.Read(ref replacementLostSignals));
    await replacement.StopAsync();
    Equal(0, supervisor.Health.ActiveObservations);
}

static async Task ObservationStopCoordinatesPendingStartAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "cancellablelate");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            RequestTimeout = TimeSpan.FromSeconds(2),
            HeartbeatInterval = TimeSpan.FromMilliseconds(500),
            HeartbeatTimeout = TimeSpan.FromSeconds(3)
        });
    await using var source = supervisor.Create();
    var start = source.StartAsync(
        42,
        _ => ValueTask.CompletedTask);
    await WaitUntilAsync(
        () => supervisor.Health.State is ProviderSupervisorState.Ready,
        TimeSpan.FromSeconds(2));
    False(start.IsCompleted);

    using var canceledCaller = new CancellationTokenSource();
    canceledCaller.Cancel();
    var stop = source.StopAsync(canceledCaller.Token);
    await Task.Delay(100);
    False(stop.IsCompleted);

    await start;
    await stop;
    Equal(0, supervisor.Health.ActiveObservations);
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
}

static async Task ObservationDisposeCoordinatesPendingStartAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "cancellablelate");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            RequestTimeout = TimeSpan.FromSeconds(2),
            HeartbeatInterval = TimeSpan.FromMilliseconds(500),
            HeartbeatTimeout = TimeSpan.FromSeconds(3)
        });
    var source = supervisor.Create();
    var start = source.StartAsync(
        42,
        _ => ValueTask.CompletedTask);
    await WaitUntilAsync(
        () => supervisor.Health.State is ProviderSupervisorState.Ready,
        TimeSpan.FromSeconds(2));
    False(start.IsCompleted);

    var dispose = source.DisposeAsync().AsTask();
    await Task.Delay(100);
    False(dispose.IsCompleted);

    await start;
    await dispose;
    Equal(0, supervisor.Health.ActiveObservations);
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
}

static async Task ObservationSourceTerminalAndRetryAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    await using var supervisor = new ProviderSupervisor(Options(workerPath));

    await using (var stoppedBeforeStart = supervisor.Create())
    {
        await stoppedBeforeStart.StopAsync();
        await ExpectInvalidOperationAsync(() =>
            stoppedBeforeStart.StartAsync(
                42,
                _ => ValueTask.CompletedTask));
    }

    var disposedBeforeStart = supervisor.Create();
    await disposedBeforeStart.DisposeAsync();
    await ExpectInvalidOperationAsync(() =>
        disposedBeforeStart.StartAsync(
            42,
            _ => ValueTask.CompletedTask));
    Equal(ProviderSupervisorState.Stopped, supervisor.Health.State);
    Equal(0L, supervisor.Health.Generation);

    await using var started = supervisor.Create();
    await started.StartAsync(
        42,
        _ => ValueTask.CompletedTask);
    Equal(1, supervisor.Health.ActiveObservations);
    using var canceledStop = new CancellationTokenSource();
    canceledStop.Cancel();
    await ExpectCancellationAsync(started.StopAsync(canceledStop.Token));
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
    Equal(1, supervisor.Health.ActiveObservations);

    await started.StopAsync();
    Equal(0, supervisor.Health.ActiveObservations);
    Equal(1L, supervisor.Health.Generation);
}

static async Task RejectedObservationStopFailsClosedAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "rejectstopobservation");
    await using var supervisor = new ProviderSupervisor(Options(workerPath));
    await using var source = supervisor.Create();
    await source.StartAsync(
        42,
        _ => ValueTask.CompletedTask);
    Equal(1, supervisor.Health.ActiveObservations);
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "Rejected-stop test did not observe the worker process ID.");

    await ExpectProtocolFailureAsync(
        source.StopAsync(),
        "PROVIDER_OBSERVATION_STOP_REJECTED");
    await WaitUntilAsync(
        () => supervisor.Health.State is ProviderSupervisorState.Faulted,
        TimeSpan.FromSeconds(5));
    Equal(
        "PROVIDER_OBSERVATION_STOP_REJECTED",
        supervisor.Health.LastFailureCode);
    Equal(0, supervisor.Health.ActiveObservations);
    await WaitUntilAsync(
        () => !IsProcessAlive(workerProcessId),
        TimeSpan.FromSeconds(5));
}

static async Task RejectedObservationStopReleasesReservationAsync(
    string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "rejectstopobservation");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            MaximumRestarts = 1,
            MinimumRestartBackoff = TimeSpan.Zero,
            MaximumRestartBackoff = TimeSpan.Zero
        });
    await using var manager = new UiObservationSessionManager(
        supervisor,
        supervisor,
        supervisor,
        new SnapshotDiffer());
    var request = new UiObservationStartRequest(
        NativeWindowHandle: 42,
        DebounceMs: 25,
        CaptureTimeoutMs: 2000,
        JournalCapacity: 64,
        SnapshotCapacity: 4,
        SignalCapacity: 16,
        MaxConsecutiveFailures: 2);
    var first = await manager.StartAsync(request);
    _ = await manager.StopAsync(first.SessionId);
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    await WaitUntilAsync(
        () => supervisor.Health.State is ProviderSupervisorState.Ready
            && supervisor.Health.Generation == 2
            && supervisor.Health.ActiveObservations == 0,
        TimeSpan.FromSeconds(5));

    UiObservationSessionStatus? replacement = null;
    var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
    while (replacement is null)
    {
        try
        {
            replacement = await manager.StartAsync(request);
        }
        catch (UiObservationConflictException)
            when (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(25);
        }
    }

    Equal(UiObservationSessionState.Running, replacement.State);
    _ = await manager.StopAsync(replacement.SessionId);
    await WaitUntilAsync(
        () => supervisor.Health.ActiveObservations == 0,
        TimeSpan.FromSeconds(5));
}

static async Task ObservationCapacityIsAtomicAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    await using var supervisor = new ProviderSupervisor(Options(workerPath));
    await using (var invalid = supervisor.Create())
    {
        await ExpectArgumentOutOfRangeAsync(() => invalid.StartAsync(
            0,
            _ => ValueTask.CompletedTask));
    }

    Equal(ProviderSupervisorState.Stopped, supervisor.Health.State);
    Equal(0L, supervisor.Health.Generation);

    var sources = Enumerable.Range(
            0,
            ProviderProtocolConstants.MaximumObservationSessions + 1)
        .Select(_ => supervisor.Create())
        .ToArray();
    try
    {
        var starts = await Task.WhenAll(sources.Select(
            async (source, index) =>
            {
                try
                {
                    await source.StartAsync(
                        1000 + index,
                        _ => ValueTask.CompletedTask);
                    return true;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }));
        Equal(
            ProviderProtocolConstants.MaximumObservationSessions,
            starts.Count(started => started));
        Equal(1, starts.Count(started => !started));
        Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
        Equal(1L, supervisor.Health.Generation);
        Equal(
            ProviderProtocolConstants.MaximumObservationSessions,
            supervisor.Health.ActiveObservations);
    }
    finally
    {
        foreach (var source in sources)
        {
            await source.DisposeAsync();
        }
    }

    Equal(0, supervisor.Health.ActiveObservations);
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
}

static async Task CancelledStopTerminatesAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "normal");
    await using var supervisor = new ProviderSupervisor(Options(workerPath));
    _ = await supervisor.ListWindowsAsync();
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "The stop test did not observe a worker process ID.");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await supervisor.StopAsync(cancelled.Token);
    Equal(ProviderSupervisorState.Stopped, supervisor.Health.State);
    False(IsProcessAlive(workerProcessId));
}

static async Task ConcurrentDisposeJoinsShutdownAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "delayedshutdown");
    var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            RequestTimeout = TimeSpan.FromSeconds(2)
        });
    _ = await supervisor.ListWindowsAsync();
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "The concurrent dispose test did not observe a worker process ID.");
    var first = supervisor.DisposeAsync().AsTask();
    var second = supervisor.DisposeAsync().AsTask();
    await Task.Delay(50);
    False(first.IsCompleted);
    False(second.IsCompleted);
    await Task.WhenAll(first, second);
    False(IsProcessAlive(workerProcessId));
    Equal(ProviderSupervisorState.Stopped, supervisor.Health.State);
}

static async Task RunParentLossHostAsync(string[] helperArgs)
{
    if (helperArgs.Length != 3)
    {
        throw new ArgumentException(
            "Parent-loss helper requires worker and marker paths.");
    }

    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "hang");
    await using var supervisor = new ProviderSupervisor(
        Options(helperArgs[1]) with
        {
            RequestTimeout = TimeSpan.FromMinutes(1),
            HeartbeatTimeout = TimeSpan.FromMinutes(2)
        });
    var hungRequest = supervisor.ListWindowsAsync();
    await WaitUntilAsync(
        () => supervisor.Health.WorkerProcessId is > 0,
        TimeSpan.FromSeconds(5));
    var workerProcessId = supervisor.Health.WorkerProcessId!.Value;
    File.WriteAllText(
        helperArgs[2],
        workerProcessId.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
    await Task.Delay(Timeout.InfiniteTimeSpan);
    GC.KeepAlive(hungRequest);
}

static async Task ParentLossKillsHungWorkerAsync(string workerPath)
{
    var markerPath = Path.Combine(
        AppContext.BaseDirectory,
        $"parent-loss-{Guid.NewGuid():N}.pid");
    Process? parent = null;
    int? workerProcessId = null;
    try
    {
        var processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException(
                "The runtime self-test process path is unavailable.");
        var startInfo = new ProcessStartInfo
        {
            FileName = processPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (string.Equals(
                Path.GetFileNameWithoutExtension(processPath),
                "dotnet",
                StringComparison.OrdinalIgnoreCase))
        {
            startInfo.ArgumentList.Add(
                System.Reflection.Assembly.GetExecutingAssembly().Location);
        }

        startInfo.ArgumentList.Add("--parent-loss-host");
        startInfo.ArgumentList.Add(workerPath);
        startInfo.ArgumentList.Add(markerPath);
        parent = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "The disposable provider parent could not be started.");
        await WaitUntilAsync(
            () => File.Exists(markerPath) || parent.HasExited,
            TimeSpan.FromSeconds(8));
        if (parent.HasExited)
        {
            throw new InvalidOperationException(
                $"The disposable provider parent exited early ({parent.ExitCode}).");
        }

        workerProcessId = int.Parse(
            File.ReadAllText(markerPath),
            System.Globalization.CultureInfo.InvariantCulture);
        True(IsProcessAlive(workerProcessId.Value));
        parent.Kill(entireProcessTree: false);
        await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await WaitUntilAsync(
            () => !IsProcessAlive(workerProcessId.Value),
            TimeSpan.FromSeconds(5));
    }
    finally
    {
        if (parent is not null)
        {
            try
            {
                if (!parent.HasExited)
                {
                    parent.Kill(entireProcessTree: true);
                    await parent.WaitForExitAsync()
                        .WaitAsync(TimeSpan.FromSeconds(3));
                }
            }
            catch
            {
                // Test-owned emergency cleanup continues below.
            }

            parent.Dispose();
        }

        if (workerProcessId is int orphanedWorker
            && IsProcessAlive(orphanedWorker))
        {
            try
            {
                using var worker = Process.GetProcessById(orphanedWorker);
                worker.Kill(entireProcessTree: true);
                await worker.WaitForExitAsync()
                    .WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // The test still reports the failed physical-exit assertion.
            }
        }

        try
        {
            File.Delete(markerPath);
        }
        catch
        {
            // Marker cleanup cannot hide the physical-lifetime assertion.
        }
    }
}

static async Task ExpectFaultAsync(
    string workerPath,
    string mode,
    string expectedFailureCode,
    bool assertInitiatingFailureCode = false)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        mode);
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath));
    int? workerProcessId = null;
    Exception? initiatingFailure = null;
    try
    {
        var request = supervisor.ListWindowsAsync();
        for (var index = 0; index < 100
            && !request.IsCompleted
            && workerProcessId is null; index++)
        {
            workerProcessId = supervisor.Health.WorkerProcessId;
            await Task.Delay(20);
        }

        await request;
        throw new InvalidOperationException(
            $"Fault mode '{mode}' unexpectedly completed.");
    }
    catch (Exception ex) when (ex is not InvalidOperationException
        || !ex.Message.Contains("unexpectedly", StringComparison.Ordinal))
    {
        initiatingFailure = ex;
    }

    if (assertInitiatingFailureCode)
    {
        if (initiatingFailure is not ProviderProtocolException protocol)
        {
            throw new InvalidOperationException(
                $"Fault mode '{mode}' did not expose a protocol-coded initiating failure.",
                initiatingFailure);
        }

        Equal(expectedFailureCode, protocol.ErrorCode);
    }

    await WaitUntilAsync(
        () => supervisor.Health.State
            is ProviderSupervisorState.Faulted,
        TimeSpan.FromSeconds(5));
    var health = supervisor.Health;
    Equal(expectedFailureCode, health.LastFailureCode);
    Equal(1L, health.Generation);
    Equal(0, health.RestartCount);
    Equal(0, health.RestartBudgetRemaining);
    var processId = workerProcessId
        ?? throw new InvalidOperationException(
            $"Fault mode '{mode}' did not expose its launched process ID.");
    await WaitUntilAsync(
        () => !IsProcessAlive(processId),
        TimeSpan.FromSeconds(5));

    await ExpectSupervisorFailureAsync(
        supervisor.ListWindowsAsync(),
        expectedFailureCode);
    Equal(1L, supervisor.Health.Generation);
}

static async Task ExpectDuplicateResponseAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "duplicateresponse");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath));
    _ = await supervisor.ListWindowsAsync();
    await WaitUntilAsync(
        () => supervisor.Health.State is ProviderSupervisorState.Faulted,
        TimeSpan.FromSeconds(5));
    Equal(
        "PROVIDER_RESPONSE_UNEXPECTED",
        supervisor.Health.LastFailureCode);
    Equal(1L, supervisor.Health.Generation);
    Equal(0, supervisor.Health.RestartCount);
}

static async Task ExpectHeartbeatLossAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "noheartbeat");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            HeartbeatInterval = TimeSpan.FromMilliseconds(250),
            HeartbeatTimeout = TimeSpan.FromMilliseconds(800)
        });
    _ = await supervisor.ListWindowsAsync();
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "Heartbeat-loss test did not observe the worker process ID.");

    await WaitUntilAsync(
        () => supervisor.Health.State
            is ProviderSupervisorState.Degraded
                or ProviderSupervisorState.Faulted,
        TimeSpan.FromSeconds(5));
    Equal("PROVIDER_HEARTBEAT_LOST", supervisor.Health.LastFailureCode);
    await WaitUntilAsync(
        () => !IsProcessAlive(workerProcessId),
        TimeSpan.FromSeconds(5));
}

static async Task HungPingCannotDelayHeartbeatLossAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "hungpingnoheartbeat");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            RequestTimeout = TimeSpan.FromSeconds(10),
            HeartbeatInterval = TimeSpan.FromMilliseconds(250),
            HeartbeatTimeout = TimeSpan.FromMilliseconds(800)
        });
    _ = await supervisor.ListWindowsAsync();
    var workerProcessId = supervisor.Health.WorkerProcessId
        ?? throw new InvalidOperationException(
            "Hung-ping heartbeat test did not observe the worker process ID.");
    var stopwatch = Stopwatch.StartNew();
    await WaitUntilAsync(
        () => supervisor.Health.State
            is ProviderSupervisorState.Degraded
                or ProviderSupervisorState.Faulted,
        TimeSpan.FromSeconds(3));
    stopwatch.Stop();
    Equal("PROVIDER_HEARTBEAT_LOST", supervisor.Health.LastFailureCode);
    True(stopwatch.Elapsed < TimeSpan.FromSeconds(3));
    await WaitUntilAsync(
        () => !IsProcessAlive(workerProcessId),
        TimeSpan.FromSeconds(5));
}

static async Task PingDoesNotRefreshHeartbeatAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    var baseline = client.LastHeartbeatUtc;

    var ping = client.PingAsync(TimeSpan.FromSeconds(1));
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not emit a ping request.");
    Equal(ProviderMessageKind.Request, request.Kind);
    Equal(ProviderOperation.Ping, request.Operation);
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            pair.Generation,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation,
                0)));
    _ = await ping;

    Equal(baseline, client.LastHeartbeatUtc);
}

static async Task ValidHeartbeatRefreshesAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    var baseline = client.LastHeartbeatUtc;

    await Task.Delay(20);
    await WriteHeartbeatAsync(
        worker,
        pair.Generation,
        pair.WorkerProcessId);
    await WaitUntilAsync(
        () => client.LastHeartbeatUtc > baseline,
        TimeSpan.FromSeconds(2));
    False(client.Completion.IsCompleted);
}

static async Task InvalidHeartbeatIdentityAsync(bool wrongGeneration)
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    var baseline = client.LastHeartbeatUtc;

    await WriteHeartbeatAsync(
        worker,
        wrongGeneration ? pair.Generation + 1 : pair.Generation,
        wrongGeneration
            ? pair.WorkerProcessId
            : pair.WorkerProcessId + 1,
        envelopeGeneration: pair.Generation);
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_HEARTBEAT_IDENTITY_MISMATCH");
    Equal(baseline, client.LastHeartbeatUtc);
}

static async Task HeartbeatPayloadRequiredAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    var baseline = client.LastHeartbeatUtc;

    await ProviderFrameCodec.WriteAsync(
        worker,
        new ProviderEnvelope(
            ProviderProtocolConstants.SchemaVersion,
            ProviderMessageKind.Heartbeat,
            ProviderRequestId.New(),
            pair.Generation,
            ProviderOperation.Ping,
            SentAtUtc: DateTimeOffset.UtcNow));
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_PAYLOAD_REQUIRED");
    Equal(baseline, client.LastHeartbeatUtc);
}

static async Task HandshakeIdentityIsExactAsync()
{
    const string nonce =
        "provider-client-selftest-nonce-0123456789abcdef";
    const string otherNonce =
        "provider-client-selftest-other-0123456789abcdef";
    await ExpectHandshakeFailureAsync(
        otherNonce,
        nonce,
        4242,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        ProviderProtocolConstants.SchemaVersion,
        "PROVIDER_HANDSHAKE_IDENTITY_NONCE_MISMATCH");
    await ExpectHandshakeFailureAsync(
        nonce,
        otherNonce,
        4242,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        ProviderProtocolConstants.SchemaVersion,
        "PROVIDER_HANDSHAKE_IDENTITY_NONCE_MISMATCH");
    await ExpectHandshakeFailureAsync(
        nonce,
        nonce,
        4243,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        ProviderProtocolConstants.SchemaVersion,
        "PROVIDER_HANDSHAKE_IDENTITY_WORKER_MISMATCH");
    await ExpectHandshakeFailureAsync(
        nonce,
        nonce,
        4242,
        Environment.ProcessId + 1,
        AgentAccessVersion.Product,
        ProviderProtocolConstants.SchemaVersion,
        "PROVIDER_HANDSHAKE_IDENTITY_PARENT_MISMATCH");
    await ExpectHandshakeFailureAsync(
        nonce,
        nonce,
        4242,
        Environment.ProcessId,
        "0.0.0-substituted",
        ProviderProtocolConstants.SchemaVersion,
        "PROVIDER_HANDSHAKE_IDENTITY_PRODUCT_MISMATCH");
    await ExpectHandshakeFailureAsync(
        nonce,
        nonce,
        4242,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        "999.0",
        "PROVIDER_HANDSHAKE_PROTOCOL_MISMATCH");
}

static async Task WorkerReadyIdentityIsExactAsync(
    string workerExecutablePath,
    string workerAssemblyPath,
    bool wrongParentProcessId)
{
    if (!File.Exists(workerExecutablePath)
        || !File.Exists(workerAssemblyPath))
    {
        throw new InvalidOperationException(
            "The isolated worker executable or assembly is missing.");
    }

    const long generation = 43;
    const string nonce =
        "provider-worker-selftest-nonce-0123456789abcdef";
    var pipeName = "agentaccess-provider-worker-selftest-"
        + Guid.NewGuid().ToString("N");
    using var supervisorPipe = new NamedPipeServerStream(
        pipeName,
        PipeDirection.InOut,
        maxNumberOfServerInstances: 1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    Process? worker = null;
    try
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = workerExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(workerExecutablePath)
                ?? AppContext.BaseDirectory
        };
        startInfo.ArgumentList.Add("--pipe");
        startInfo.ArgumentList.Add(pipeName);
        startInfo.ArgumentList.Add("--nonce");
        startInfo.ArgumentList.Add(nonce);
        startInfo.ArgumentList.Add("--generation");
        startInfo.ArgumentList.Add(generation.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--parent-pid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--max-frame-bytes");
        startInfo.ArgumentList.Add(
            ProviderProtocolConstants.DefaultMaxFrameBytes.ToString(
                System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--heartbeat-interval-ms");
        startInfo.ArgumentList.Add("2000");
        worker = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "The isolated worker could not be started.");
        await supervisorPipe.WaitForConnectionAsync()
            .WaitAsync(TimeSpan.FromSeconds(2));
        var helloEnvelope = await ProviderFrameCodec.ReadAsync(
            supervisorPipe)
            .WaitAsync(TimeSpan.FromSeconds(2))
            ?? throw new InvalidOperationException(
                "The isolated worker did not emit Hello.");
        Equal(ProviderMessageKind.Hello, helloEnvelope.Kind);
        Equal(generation, helloEnvelope.Generation);
        Equal(nonce, helloEnvelope.Nonce);
        var hello = ProviderJson.ReadPayload<ProviderHello>(helloEnvelope);
        Equal(worker.Id, hello.WorkerProcessId);
        Equal(Environment.ProcessId, hello.ParentProcessId);
        Equal(AgentAccessVersion.Product, hello.ProductVersion);

        var alternateProcessId = Environment.ProcessId == int.MaxValue
            ? Environment.ProcessId - 1
            : Environment.ProcessId + 1;
        var ready = new ProviderReady(
            nonce,
            wrongParentProcessId
                ? alternateProcessId
                : Environment.ProcessId,
            wrongParentProcessId
                ? AgentAccessVersion.Product
                : "0.0.0-substituted",
            ProviderProtocolConstants.SchemaVersion);
        await ProviderFrameCodec.WriteAsync(
            supervisorPipe,
            ProviderEnvelope.Create(
                ProviderMessageKind.Ready,
                ProviderRequestId.New(),
                generation,
                ProviderOperation.None,
                ready,
                nonce));
        await worker.WaitForExitAsync()
            .WaitAsync(TimeSpan.FromSeconds(3));
        True(worker.ExitCode != 0);
        ExpectWorkerReadyValidationFailure(
            workerAssemblyPath,
            ready,
            Environment.ProcessId,
            wrongParentProcessId
                ? "PROVIDER_HANDSHAKE_IDENTITY_PARENT_MISMATCH"
                : "PROVIDER_HANDSHAKE_IDENTITY_PRODUCT_MISMATCH");
    }
    finally
    {
        if (worker is not null)
        {
            try
            {
                if (!worker.HasExited)
                {
                    worker.Kill(entireProcessTree: true);
                    await worker.WaitForExitAsync()
                        .WaitAsync(TimeSpan.FromSeconds(3));
                }
            }
            catch
            {
                // The test-owned process is bounded by the failed assertion.
            }

            worker.Dispose();
        }
    }
}

static void ExpectWorkerReadyValidationFailure(
    string workerAssemblyPath,
    ProviderReady ready,
    int expectedSupervisorProcessId,
    string expectedCode)
{
    var workerAssembly = System.Reflection.Assembly.LoadFrom(
        workerAssemblyPath);
    var hostType = workerAssembly.GetType(
        "AgentAccess.Provider.Worker.ProviderWorkerHost",
        throwOnError: true)!;
    var validate = hostType.GetMethod(
        "ValidateReadyIdentity",
        System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Static)
        ?? throw new InvalidOperationException(
            "The isolated worker Ready validator was unavailable.");
    try
    {
        validate.Invoke(
            null,
            new object[] { ready, expectedSupervisorProcessId });
        throw new InvalidOperationException(
            $"Expected provider protocol failure '{expectedCode}'.");
    }
    catch (System.Reflection.TargetInvocationException ex)
        when (ex.InnerException is ProviderProtocolException protocol)
    {
        Equal(expectedCode, protocol.ErrorCode);
    }
}

static async Task PreHandshakeMessageRejectedAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await WriteHeartbeatAsync(
        worker,
        pair.Generation,
        pair.WorkerProcessId);
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_MESSAGE_UNEXPECTED");
}

static async Task ImmediateHeartbeatAfterReadyAsync()
{
    const string nonce =
        "provider-client-selftest-nonce-0123456789abcdef";
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    var handshake = client.HandshakeAsync(
        nonce,
        pair.WorkerProcessId,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        TimeSpan.FromSeconds(2));
    var workerHandshake = Task.Run(async () =>
    {
        await ProviderFrameCodec.WriteAsync(
            worker,
            ProviderEnvelope.Create(
                ProviderMessageKind.Hello,
                ProviderRequestId.New(),
                pair.Generation,
                ProviderOperation.None,
                new ProviderHello(
                    nonce,
                    pair.WorkerProcessId,
                    Environment.ProcessId,
                    AgentAccessVersion.Product,
                    ProviderProtocolConstants.SchemaVersion),
                nonce));
        _ = await ProviderFrameCodec.ReadAsync(worker)
            .WaitAsync(TimeSpan.FromSeconds(2))
            ?? throw new InvalidOperationException(
                "The client did not emit Ready.");
        await WriteHeartbeatAsync(
            worker,
            pair.Generation,
            pair.WorkerProcessId);
    });
    await Task.WhenAll(handshake, workerHandshake);
    await Task.Delay(50);
    False(client.Completion.IsCompleted);
}

static async Task HandshakeReadyWriteIsBoundedAsync()
{
    const string nonce =
        "provider-client-selftest-nonce-0123456789abcdef";
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    var handshake = client.HandshakeAsync(
        nonce,
        pair.WorkerProcessId,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        TimeSpan.FromMilliseconds(200));
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Hello,
            ProviderRequestId.New(),
            pair.Generation,
            ProviderOperation.None,
            new ProviderHello(
                nonce,
                pair.WorkerProcessId,
                Environment.ProcessId,
                AgentAccessVersion.Product,
                ProviderProtocolConstants.SchemaVersion),
            nonce));

    await Task.Delay(600);
    True(handshake.IsCompleted);
    try
    {
        await handshake;
        throw new InvalidOperationException(
            "The blocked ready write ignored the handshake deadline.");
    }
    catch (TimeoutException)
    {
        // The same startup deadline covers Hello receipt and Ready write.
    }

    await ExpectProtocolFailureAsync(
        client.PingAsync(TimeSpan.FromSeconds(2)),
        "PROVIDER_HANDSHAKE_TIMEOUT");
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_HANDSHAKE_TIMEOUT");
}

static async Task RequestWriteIsBoundedAsync()
{
    await using var client = new ProviderClient(
        new PartialWriteDuplexStream(),
        generation: 42);
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        _ = await client.PingAsync(TimeSpan.FromMilliseconds(200));
        throw new InvalidOperationException(
            "The blocked request write ignored its deadline.");
    }
    catch (ProviderRequestTimeoutException)
    {
        stopwatch.Stop();
        True(stopwatch.Elapsed < TimeSpan.FromSeconds(2));
    }

    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_REQUEST_TIMEOUT");
    await ExpectProtocolFailureAsync(
        client.PingAsync(TimeSpan.FromSeconds(2)),
        "PROVIDER_REQUEST_TIMEOUT");
}

static async Task PartialRequestWriteFailsClosedAsync()
{
    await using var client = new ProviderClient(
        new HeaderThenThrowDuplexStream(),
        generation: 42);
    await ExpectProtocolFailureAsync(
        client.PingAsync(TimeSpan.FromSeconds(2)),
        "PROVIDER_REQUEST_WRITE_FAILED");
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_REQUEST_WRITE_FAILED");
    await ExpectProtocolFailureAsync(
        client.PingAsync(TimeSpan.FromSeconds(2)),
        "PROVIDER_REQUEST_WRITE_FAILED");
}

static async Task CancelledWriteWaiterPreservesTransportAsync()
{
    for (var iteration = 0; iteration < 20; iteration++)
    {
        var stream = new BlockingDuplexStream();
        var client = new ProviderClient(stream, generation: 42);
        var first = client.PingAsync(TimeSpan.FromSeconds(5));
        await stream.WriteStarted.WaitAsync(TimeSpan.FromSeconds(2));
        using var cancellation = new CancellationTokenSource();
        var waiting = client.PingAsync(
            TimeSpan.FromSeconds(5),
            cancellation.Token);
        cancellation.Cancel();
        await ExpectCancellationAsync(waiting);
        False(client.Completion.IsCompleted);
        await client.DisposeAsync();
        await ExpectCancellationAsync(first);
    }
}

static async Task InvalidRequestTimeoutsPreserveTransportAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    for (var index = 0; index < 70; index++)
    {
        await ExpectArgumentOutOfRangeAsync(() =>
            client.PingAsync(TimeSpan.Zero));
    }

    var ping = client.PingAsync(TimeSpan.FromSeconds(2));
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not remain usable after invalid request timeouts.");
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            pair.Generation,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation,
                0)));
    _ = await ping;
}

static async Task PreCancelledRequestsPreserveTransportAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    for (var index = 0; index < 70; index++)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await ExpectCancellationAsync(client.PingAsync(
            TimeSpan.FromSeconds(5),
            cancellation.Token));
    }

    var ping = client.PingAsync(TimeSpan.FromSeconds(2));
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not remain usable after pre-cancelled sends.");
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            pair.Generation,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation,
                0)));
    _ = await ping;
}

static async Task SendAfterReaderFailureAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Heartbeat,
            ProviderRequestId.New(),
            pair.Generation + 1,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation + 1,
                0)));
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_GENERATION_MISMATCH");
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    await ExpectProtocolFailureAsync(
        client.PingAsync(TimeSpan.FromSeconds(5)),
        "PROVIDER_GENERATION_MISMATCH");
    stopwatch.Stop();
    True(stopwatch.Elapsed < TimeSpan.FromSeconds(1));
}

static async Task WrongOperationErrorRejectedAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    var ping = client.PingAsync(TimeSpan.FromSeconds(2));
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not emit a ping request.");
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Error(
            request.RequestId,
            pair.Generation,
            ProviderOperation.ListWindows,
            "ATTACKER_SELECTED",
            "Synthetic wrong-operation error."));
    await ExpectProtocolFailureAsync(
        ping,
        "PROVIDER_OPERATION_MISMATCH");
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_OPERATION_MISMATCH");
}

static async Task UnsolicitedShutdownRejectedAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Shutdown,
            ProviderRequestId.New(),
            pair.Generation,
            ProviderOperation.Shutdown,
            new ProviderShutdownResponse(true)));
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_MESSAGE_UNEXPECTED");
}

static async Task CancelledRequestLateResponseAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    using var cancellation = new CancellationTokenSource();
    var ping = client.PingAsync(
        TimeSpan.FromSeconds(5),
        cancellation.Token);
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not emit the cancellable request.");
    cancellation.Cancel();
    await ExpectCancellationAsync(ping);
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            pair.Generation,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation,
                0)));
    await Task.Delay(50);
    False(client.Completion.IsCompleted);

    var secondPing = client.PingAsync(TimeSpan.FromSeconds(1));
    var secondRequest = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not remain usable after a late response.");
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            secondRequest.RequestId,
            pair.Generation,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation,
                0)));
    _ = await secondPing;
}

static async Task CancelledRequestTombstonesAreBoundedAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);

    for (var index = 0; index <= 64; index++)
    {
        using var cancellation = new CancellationTokenSource();
        var ping = client.PingAsync(
            TimeSpan.FromSeconds(30),
            cancellation.Token);
        _ = await ProviderFrameCodec.ReadAsync(worker)
            .WaitAsync(TimeSpan.FromSeconds(2))
            ?? throw new InvalidOperationException(
                "The client did not emit the cancellable request.");
        cancellation.Cancel();
        if (index < 64)
        {
            await ExpectCancellationAsync(ping);
        }
        else
        {
            await ExpectProtocolFailureAsync(
                ping,
                "PROVIDER_ABANDONED_REQUEST_CAPACITY");
        }
    }

    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_ABANDONED_REQUEST_CAPACITY");
}

static async Task ExpiredCancelledResponseFailsClosedAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    using var cancellation = new CancellationTokenSource();
    var ping = client.PingAsync(
        TimeSpan.FromMilliseconds(150),
        cancellation.Token);
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not emit the cancellable request.");
    cancellation.Cancel();
    await ExpectCancellationAsync(ping);
    await Task.Delay(400);
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            pair.Generation,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation,
                0)));
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_RESPONSE_UNEXPECTED");
}

static async Task CancelledReadPreservesGenerationAsync(string workerPath)
{
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_PROVIDER_FAULT_MODE",
        "cancellablelate");
    await using var supervisor = new ProviderSupervisor(
        Options(workerPath) with
        {
            RequestTimeout = TimeSpan.FromSeconds(2),
            HeartbeatTimeout = TimeSpan.FromSeconds(5)
        });
    using var cancellation = new CancellationTokenSource();
    var request = supervisor.ListWindowsAsync(cancellation.Token);
    await WaitUntilAsync(
        () => supervisor.Health.State is ProviderSupervisorState.Ready,
        TimeSpan.FromSeconds(2));
    var generation = supervisor.Health.Generation;
    cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));
    await ExpectCancellationAsync(request);
    await Task.Delay(500);
    Equal(ProviderSupervisorState.Ready, supervisor.Health.State);
    Equal(generation, supervisor.Health.Generation);
    Equal(0, supervisor.Health.RestartCount);
    _ = await supervisor.ListWindowsAsync();
    Equal(generation, supervisor.Health.Generation);
}

static async Task EventQueueDropsRemainBoundedAsync()
{
    var pair = await CreateProviderClientPairAsync(eventCapacity: 16);
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    await StartClientObservationAsync(
        client,
        worker,
        pair.Generation,
        "bounded-event-session");
    await StartClientObservationAsync(
        client,
        worker,
        pair.Generation,
        "terminal-event-session");
    var releaseHandler = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var terminalDelivered = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    client.EventReceived += envelope =>
    {
        var item = ProviderJson.ReadPayload<
            ProviderObservationSignalEvent>(envelope);
        if (item.Signal.Kind is UiObservationSignalKind.WindowClosed)
        {
            terminalDelivered.TrySetResult();
        }

        return new ValueTask(releaseHandler.Task);
    };
    try
    {
        for (var index = 0; index < 64; index++)
        {
            await ProviderFrameCodec.WriteAsync(
                worker,
                ProviderEnvelope.Create(
                    ProviderMessageKind.Event,
                    ProviderRequestId.New(),
                    pair.Generation,
                    ProviderOperation.StartObservation,
                    new ProviderObservationSignalEvent(
                        "bounded-event-session",
                        new UiObservationSignal(
                            UiObservationSignalKind.PropertyChanged,
                            DateTimeOffset.UtcNow))));
        }

        await WaitUntilAsync(
            () => client.DroppedEvents > 0,
            TimeSpan.FromSeconds(2));
        await ProviderFrameCodec.WriteAsync(
            worker,
            ProviderEnvelope.Create(
                ProviderMessageKind.Event,
                ProviderRequestId.New(),
                pair.Generation,
                ProviderOperation.StartObservation,
                new ProviderObservationSignalEvent(
                    "terminal-event-session",
                    new UiObservationSignal(
                        UiObservationSignalKind.WindowClosed,
                        DateTimeOffset.UtcNow))));
        releaseHandler.TrySetResult();
        await terminalDelivered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        False(client.Completion.IsCompleted);
    }
    finally
    {
        releaseHandler.TrySetResult();
    }
}

static async Task ForgedProviderGenerationLossRejectedAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Event,
            ProviderRequestId.New(),
            pair.Generation,
            ProviderOperation.StartObservation,
            new ProviderObservationSignalEvent(
                "forged-generation-session",
                new UiObservationSignal(
                    UiObservationSignalKind.ProviderGenerationLost,
                    DateTimeOffset.UtcNow,
                    "PROVIDER_GENERATION_LOST"))));
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_EVENT_SIGNAL_INVALID");
}

static async Task HungEventHandlerIsQuarantinedAsync()
{
    var pair = await CreateProviderClientPairAsync(eventCapacity: 16);
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    await StartClientObservationAsync(
        client,
        worker,
        pair.Generation,
        "hung-handler-session");
    var releaseHandler = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var handlerStarted = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var invocationCount = 0;
    client.EventReceived += _ =>
    {
        Interlocked.Increment(ref invocationCount);
        handlerStarted.TrySetResult();
        return new ValueTask(releaseHandler.Task);
    };
    try
    {
        await ProviderFrameCodec.WriteAsync(
            worker,
            ObservationEnvelope(
                pair.Generation,
                "hung-handler-session"));
        await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        for (var index = 0; index < 10; index++)
        {
            await ProviderFrameCodec.WriteAsync(
                worker,
                ObservationEnvelope(
                    pair.Generation,
                    "hung-handler-session"));
        }

        await Task.Delay(TimeSpan.FromMilliseconds(1400));
        Equal(1, Volatile.Read(ref invocationCount));
        False(client.Completion.IsCompleted);
    }
    finally
    {
        releaseHandler.TrySetResult();
    }
}

static async Task SynchronousEventHandlerIsQuarantinedAsync()
{
    var pair = await CreateProviderClientPairAsync(eventCapacity: 16);
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    await StartClientObservationAsync(
        client,
        worker,
        pair.Generation,
        "sync-handler-session");
    using var releaseHandler = new ManualResetEventSlim();
    var handlerStarted = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var invocationCount = 0;
    client.EventReceived += _ =>
    {
        Interlocked.Increment(ref invocationCount);
        handlerStarted.TrySetResult();
        releaseHandler.Wait();
        return ValueTask.CompletedTask;
    };
    try
    {
        await ProviderFrameCodec.WriteAsync(
            worker,
            ObservationEnvelope(
                pair.Generation,
                "sync-handler-session"));
        await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(
            () => client.DroppedEvents == 1,
            TimeSpan.FromSeconds(2));
        await ProviderFrameCodec.WriteAsync(
            worker,
            ObservationEnvelope(
                pair.Generation,
                "sync-handler-session"));
        await Task.Delay(200);
        Equal(1, Volatile.Read(ref invocationCount));
        False(client.Completion.IsCompleted);
    }
    finally
    {
        releaseHandler.Set();
    }
}

static async Task EventAbortPreservesPendingFailureAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    const string sessionId = "terminal-failure-session";
    await StartClientObservationAsync(
        client,
        worker,
        pair.Generation,
        sessionId);
    client.EventReceived += _ => ValueTask.FromException(
        new InvalidOperationException(
            "Synthetic terminal delivery failure."));

    var pending = client.PingAsync(TimeSpan.FromSeconds(5));
    _ = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The in-flight request was not written.");
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Event,
            ProviderRequestId.New(),
            pair.Generation,
            ProviderOperation.StartObservation,
            new ProviderObservationSignalEvent(
                sessionId,
                new UiObservationSignal(
                    UiObservationSignalKind.WindowClosed,
                    DateTimeOffset.UtcNow))));

    await ExpectProtocolFailureAsync(
        pending,
        "PROVIDER_EVENT_DELIVERY_FAILED");
    await ExpectProtocolFailureAsync(
        client.Completion,
        "PROVIDER_EVENT_DELIVERY_FAILED");
    await ExpectProtocolFailureAsync(
        client.PingAsync(TimeSpan.FromSeconds(1)),
        "PROVIDER_EVENT_DELIVERY_FAILED");
}

static ProviderEnvelope ObservationEnvelope(
    long generation,
    string sessionId) =>
    ProviderEnvelope.Create(
        ProviderMessageKind.Event,
        ProviderRequestId.New(),
        generation,
        ProviderOperation.StartObservation,
        new ProviderObservationSignalEvent(
            sessionId,
            new UiObservationSignal(
                UiObservationSignalKind.PropertyChanged,
                DateTimeOffset.UtcNow)));

static async Task StartClientObservationAsync(
    ProviderClient client,
    Stream worker,
    long generation,
    string sessionId)
{
    var start = client.SendAsync<
        ProviderStartObservationRequest,
        ProviderObservationResponse>(
        ProviderOperation.StartObservation,
        new ProviderStartObservationRequest(sessionId, 42),
        TimeSpan.FromSeconds(2));
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client observation request was not written.");
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            generation,
            ProviderOperation.StartObservation,
            new ProviderObservationResponse(sessionId, Accepted: true)));
    var response = await start;
    Equal(sessionId, response.SessionId);
    Equal(true, response.Accepted);
}

static async Task ObservationResponseSessionIdentityIsExactAsync()
{
    foreach (var operation in new[]
    {
        ProviderOperation.StartObservation,
        ProviderOperation.StopObservation
    })
    {
        var pair = await CreateProviderClientPairAsync();
        await using var client = pair.Client;
        using var worker = pair.Worker;
        await HandshakeClientAsync(client, worker);
        const string expectedSession = "expected-observation-session";
        Task<ProviderObservationResponse> response = operation switch
        {
            ProviderOperation.StartObservation => client.SendAsync<
                ProviderStartObservationRequest,
                ProviderObservationResponse>(
                operation,
                new ProviderStartObservationRequest(
                    expectedSession,
                    42),
                TimeSpan.FromSeconds(2)),
            _ => client.SendAsync<
                ProviderStopObservationRequest,
                ProviderObservationResponse>(
                operation,
                new ProviderStopObservationRequest(expectedSession),
                TimeSpan.FromSeconds(2))
        };
        var request = await ProviderFrameCodec.ReadAsync(worker)
            .WaitAsync(TimeSpan.FromSeconds(2))
            ?? throw new InvalidOperationException(
                "The client did not emit the observation request.");
        await ProviderFrameCodec.WriteAsync(
            worker,
            ProviderEnvelope.Create(
                ProviderMessageKind.Response,
                request.RequestId,
                pair.Generation,
                operation,
                new ProviderObservationResponse(
                    "different-observation-session",
                    Accepted: true)));
        await ExpectProtocolFailureAsync(
            response,
            "PROVIDER_OBSERVATION_SESSION_MISMATCH");
        await ExpectProtocolFailureAsync(
            client.Completion,
            "PROVIDER_OBSERVATION_SESSION_MISMATCH");
    }
}

static async Task ObservationLifecycleOrderingIsExactAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    const string sessionId = "ordered-observation-session";
    var stop = client.SendAsync<
        ProviderStopObservationRequest,
        ProviderObservationResponse>(
        ProviderOperation.StopObservation,
        new ProviderStopObservationRequest(sessionId),
        TimeSpan.FromSeconds(2));
    var stopRequest = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not emit the observation stop request.");

    await ExpectProtocolFailureAsync(
        client.SendAsync<
            ProviderStartObservationRequest,
            ProviderObservationResponse>(
            ProviderOperation.StartObservation,
            new ProviderStartObservationRequest(sessionId, 42),
            TimeSpan.FromSeconds(2)),
        "PROVIDER_OBSERVATION_OPERATION_IN_PROGRESS");

    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            stopRequest.RequestId,
            pair.Generation,
            ProviderOperation.StopObservation,
            new ProviderObservationResponse(sessionId, Accepted: true)));
    _ = await stop;

    await ExpectProtocolFailureAsync(
        client.SendAsync<
            ProviderStartObservationRequest,
            ProviderObservationResponse>(
            ProviderOperation.StartObservation,
            new ProviderStartObservationRequest(sessionId, 42),
            TimeSpan.FromSeconds(2)),
        "PROVIDER_OBSERVATION_SESSION_REUSED");
    False(client.Completion.IsCompleted);
}

static async Task ObservationPayloadOperationIdentityIsExactAsync()
{
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    await HandshakeClientAsync(client, worker);
    for (var index = 0; index < 70; index++)
    {
        await ExpectProtocolFailureAsync(
            client.SendAsync<
                ProviderStartObservationRequest,
                ProviderPingResponse>(
                ProviderOperation.Ping,
                new ProviderStartObservationRequest(
                    $"mismatched-session-{index}",
                    42),
                TimeSpan.FromSeconds(2)),
            "PROVIDER_OPERATION_MISMATCH");
    }

    var ping = client.PingAsync(TimeSpan.FromSeconds(2));
    var request = await ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2))
        ?? throw new InvalidOperationException(
            "The client did not remain usable after local payload rejection.");
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            pair.Generation,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                pair.WorkerProcessId,
                pair.Generation,
                0)));
    _ = await ping;
    False(client.Completion.IsCompleted);
}

static async Task ExpectHandshakeFailureAsync(
    string envelopeNonce,
    string payloadNonce,
    int workerProcessId,
    int parentProcessId,
    string productVersion,
    string protocolVersion,
    string expectedCode)
{
    const string expectedNonce =
        "provider-client-selftest-nonce-0123456789abcdef";
    var pair = await CreateProviderClientPairAsync();
    await using var client = pair.Client;
    using var worker = pair.Worker;
    var handshake = client.HandshakeAsync(
        expectedNonce,
        pair.WorkerProcessId,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        TimeSpan.FromSeconds(2));
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Hello,
            ProviderRequestId.New(),
            pair.Generation,
            ProviderOperation.None,
            new ProviderHello(
                payloadNonce,
                workerProcessId,
                parentProcessId,
                productVersion,
                protocolVersion),
            envelopeNonce));
    await ExpectProtocolFailureAsync(handshake, expectedCode);
    Equal(default, client.LastHeartbeatUtc);
}

static async Task<(
    ProviderClient Client,
    NamedPipeClientStream Worker,
    long Generation,
    int WorkerProcessId)> CreateProviderClientPairAsync(
        int eventCapacity = 512)
{
    const long generation = 41;
    const int workerProcessId = 4242;
    var pipeName = "agentaccess-provider-client-selftest-"
        + Guid.NewGuid().ToString("N");
    var server = new NamedPipeServerStream(
        pipeName,
        PipeDirection.InOut,
        maxNumberOfServerInstances: 1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    var worker = new NamedPipeClientStream(
        ".",
        pipeName,
        PipeDirection.InOut,
        PipeOptions.Asynchronous);
    try
    {
        await Task.WhenAll(
                server.WaitForConnectionAsync(),
                worker.ConnectAsync())
            .WaitAsync(TimeSpan.FromSeconds(2));
        return (
            new ProviderClient(
                server,
                generation,
                eventCapacity: eventCapacity),
            worker,
            generation,
            workerProcessId);
    }
    catch
    {
        server.Dispose();
        worker.Dispose();
        throw;
    }
}

static async Task HandshakeClientAsync(
    ProviderClient client,
    Stream worker)
{
    const string nonce =
        "provider-client-selftest-nonce-0123456789abcdef";
    var handshake = client.HandshakeAsync(
        nonce,
        4242,
        Environment.ProcessId,
        AgentAccessVersion.Product,
        TimeSpan.FromSeconds(2));
    var readyTask = ProviderFrameCodec.ReadAsync(worker)
        .WaitAsync(TimeSpan.FromSeconds(2));
    await ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Hello,
            ProviderRequestId.New(),
            client.Generation,
            ProviderOperation.None,
            new ProviderHello(
                nonce,
                4242,
                Environment.ProcessId,
                AgentAccessVersion.Product,
                ProviderProtocolConstants.SchemaVersion),
            nonce));
    await handshake;
    var ready = await readyTask
        ?? throw new InvalidOperationException(
            "The client did not emit a ready message.");
    Equal(ProviderMessageKind.Ready, ready.Kind);
}

static Task WriteHeartbeatAsync(
    Stream worker,
    long payloadGeneration,
    int workerProcessId,
    long? envelopeGeneration = null) =>
    ProviderFrameCodec.WriteAsync(
        worker,
        ProviderEnvelope.Create(
            ProviderMessageKind.Heartbeat,
            ProviderRequestId.New(),
            envelopeGeneration ?? payloadGeneration,
            ProviderOperation.Ping,
            new ProviderPingResponse(
                DateTimeOffset.UtcNow,
                workerProcessId,
                payloadGeneration,
                0)));

static async Task ExpectProtocolFailureAsync(Task task, string expectedCode)
{
    try
    {
        await task.WaitAsync(TimeSpan.FromSeconds(2));
        throw new InvalidOperationException(
            $"Expected provider protocol failure '{expectedCode}'.");
    }
    catch (ProviderProtocolException ex)
    {
        Equal(expectedCode, ex.ErrorCode);
    }
}

static async Task ExpectCancellationAsync(Task task)
{
    try
    {
        await task;
        throw new InvalidOperationException(
            "Expected provider request cancellation.");
    }
    catch (OperationCanceledException)
    {
        // Expected cancellation after the request reached the worker.
    }
}

static async Task ExpectArgumentOutOfRangeAsync(Func<Task> action)
{
    try
    {
        await action();
        throw new InvalidOperationException(
            "Expected an out-of-range provider argument.");
    }
    catch (ArgumentOutOfRangeException)
    {
        // Expected local validation before worker launch.
    }
}

static async Task ExpectInvalidOperationAsync(Func<Task> action)
{
    try
    {
        await action();
        throw new InvalidOperationException(
            "Expected InvalidOperationException.");
    }
    catch (InvalidOperationException ex)
        when (!string.Equals(
            ex.Message,
            "Expected InvalidOperationException.",
            StringComparison.Ordinal))
    {
        // Expected deterministic lifecycle rejection.
    }
}

static async Task ExpectSupervisorFailureAsync(
    Task task,
    string expectedCode)
{
    try
    {
        await task;
        throw new InvalidOperationException(
            $"Expected supervisor failure '{expectedCode}'.");
    }
    catch (ProviderProtocolException ex)
    {
        Equal(expectedCode, ex.ErrorCode);
    }
}

static async Task ExpectAnyFailureAsync(Task task)
{
    try
    {
        await task;
        throw new InvalidOperationException(
            "Expected the failed generation request to fail.");
    }
    catch (InvalidOperationException ex)
        when (ex.Message.StartsWith("Expected the failed", StringComparison.Ordinal))
    {
        throw;
    }
    catch
    {
        // The original request must retain its provider failure.
    }
}

static ProviderSupervisorOptions Options(string workerPath) =>
    new ProviderSupervisorOptions(
        workerPath,
        StartupTimeout: TimeSpan.FromMilliseconds(800),
        RequestTimeout: TimeSpan.FromMilliseconds(600),
        HeartbeatInterval: TimeSpan.FromMilliseconds(250),
        HeartbeatTimeout: TimeSpan.FromMilliseconds(900),
        MaximumFrameBytes: ProviderProtocolConstants.DefaultMaxFrameBytes,
        MaximumRestarts: 0,
        RestartWindow: TimeSpan.FromMinutes(1),
        MinimumRestartBackoff: TimeSpan.Zero,
        MaximumRestartBackoff: TimeSpan.Zero).Validate();

static async Task WaitUntilAsync(
    Func<bool> predicate,
    TimeSpan timeout)
{
    var deadline = DateTimeOffset.UtcNow + timeout;
    while (!predicate())
    {
        if (DateTimeOffset.UtcNow >= deadline)
        {
            throw new TimeoutException(
                "The expected provider state transition did not occur.");
        }

        await Task.Delay(25);
    }
}

static bool IsProcessAlive(int processId)
{
    try
    {
        using var process = System.Diagnostics.Process.GetProcessById(processId);
        return !process.HasExited;
    }
    catch (ArgumentException)
    {
        return false;
    }
}

static void True(bool value)
{
    if (!value) throw new InvalidOperationException("Expected true.");
}

static void False(bool value)
{
    if (value) throw new InvalidOperationException("Expected false.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Expected '{expected}', received '{actual}'.");
    }
}

internal class BlockingDuplexStream : Stream
{
    private readonly TaskCompletionSource _writeStarted = new(
        TaskCreationOptions.RunContinuationsAsynchronously);

    public Task WriteStarted => _writeStarted.Task;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) =>
        throw new NotSupportedException();

    public override void SetLength(long value) =>
        throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        _ = buffer;
        await Task.Delay(
            Timeout.InfiniteTimeSpan,
            cancellationToken).ConfigureAwait(false);
        return 0;
    }

    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        _ = buffer;
        _writeStarted.TrySetResult();
        await Task.Delay(
            Timeout.InfiniteTimeSpan,
            cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class PartialWriteDuplexStream : BlockingDuplexStream
{
    private int _writeCount;

    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Increment(ref _writeCount) == 1)
        {
            return ValueTask.CompletedTask;
        }

        return base.WriteAsync(buffer, cancellationToken);
    }
}

internal sealed class HeaderThenThrowDuplexStream : BlockingDuplexStream
{
    private int _writeCount;

    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        _ = buffer;
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _writeCount) == 1)
        {
            return ValueTask.CompletedTask;
        }

        throw new IOException(
            "Synthetic stream failure after the provider frame header.");
    }
}

internal sealed class FakeRegistryMirror : IUiActionRegistryPublisher
{
    private readonly object _gate = new();
    private string? _snapshotId;
    private int _count;

    public bool ThrowOnPublish { get; init; }

    public string? CurrentSnapshotId
    {
        get
        {
            lock (_gate)
            {
                return _snapshotId;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public void PublishExternal(string snapshotId, int elementCount)
    {
        lock (_gate)
        {
            _snapshotId = snapshotId;
            _count = elementCount;
            if (ThrowOnPublish)
            {
                throw new InvalidOperationException(
                    "Synthetic registry mirror publication failure.");
            }
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _snapshotId = null;
            _count = 0;
        }
    }
}

internal sealed class FirstPassThenThrowPackageVerifier :
    IProviderPackageIdentityVerifier
{
    private int _attempt;

    public ProviderPackageIdentityVerification Verify(
        string workerExecutablePath)
    {
        if (Interlocked.Increment(ref _attempt) == 1)
        {
            return new ProviderFilePackageIdentityVerifier().Verify(
                workerExecutablePath);
        }

        throw new InvalidOperationException(
            "Synthetic restart identity verification failure.");
    }
}

internal sealed class FirstPassThenBlockingPackageVerifier :
    IProviderPackageIdentityVerifier,
    IDisposable
{
    private readonly ManualResetEventSlim _release = new();
    private int _attempts;

    public TaskCompletionSource SecondAttemptEntered { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ProviderPackageIdentityVerification Verify(
        string workerExecutablePath)
    {
        if (Interlocked.Increment(ref _attempts) == 1)
        {
            return new ProviderFilePackageIdentityVerifier().Verify(
                workerExecutablePath);
        }

        SecondAttemptEntered.TrySetResult();
        _release.Wait();
        return new ProviderPackageIdentityVerification(
            true,
            string.Empty);
    }

    public void Release() => _release.Set();

    public void Dispose() => _release.Dispose();
}
