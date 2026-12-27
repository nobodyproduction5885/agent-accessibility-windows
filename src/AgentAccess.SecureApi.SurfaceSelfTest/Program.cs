using AgentAccess.Api;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.SecureApi;
using AgentAccess.State;
using AgentAccess.Windows;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Text.Json;

var tests = new (string Name, Action Run)[]
{
    ("Preview rejects unsupported secure schema", PreviewRejectsUnsupportedSchema),
    ("HTTP JSON rejects duplicate wrong-case and partial requests", StrictHttpJsonRejectsAmbiguousRequests),
    ("Idempotency preflight reports an active duplicate", IdempotencyPreflightReportsInProgress),
    ("Provider registry interface resolves to the facade authority", ProviderRegistryInterfaceResolvesToFacadeAuthority),
    ("Capture target drift invalidates and cannot publish a snapshot", CaptureTargetDriftInvalidatesWithoutPublishing),
    ("Post-action target drift invalidates and cannot publish a snapshot", PostActionTargetDriftInvalidatesWithoutPublishing),
    ("Capture target must keep the authorized handle and process", CaptureTargetRequiresExpectedIdentity),
    ("Capture and observation reject post-resolution scope drift", CapturedTargetDriftIsDenied),
    ("Element search is independent from snapshot read", ElementSearchIsIndependent),
    ("Observation access rechecks revocation expiry and title drift", ObservationAccessIsRevalidated),
    ("Stopped observation remains owner-readable through terminal drain", ObservationTerminalDrainRetainsOwnership),
    ("Provider generation loss remains a first-class secure terminal event", ProviderGenerationLossRetainsSecureContract),
    ("Admin rejects unknown options before store access", AdminRejectsUnknownOptions),
    ("Admin rejects empty scope-list entries", AdminRejectsEmptyScopeEntries),
    ("Admin reports corrupt stores with a controlled failure", AdminRejectsCorruptStore),
    ("Admin help does not open the authorization store", AdminHelpDoesNotOpenStore),
    ("Approval Desk minimum layout remains responsive", ApprovalDeskLayoutIsResponsive),
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS  {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}: {ex.Message}");
    }
}

Console.WriteLine();
Console.WriteLine($"{tests.Length - failures}/{tests.Length} secure surface self-tests passed.");
return failures == 0 ? 0 : 1;

static void PreviewRejectsUnsupportedSchema()
{
    var envelope = new SecureUiActionRequest(
        new UiActionRequest("snap", "element", UiActionKind.Focus),
        SchemaVersion: "future");
    Assert(!SecureApiValidation.IsSupportedActionEnvelope(envelope));
}

static void StrictHttpJsonRejectsAmbiguousRequests()
{
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    SecureApiJson.Configure(options);
    Assert(!options.AllowDuplicateProperties);
    Assert(!options.PropertyNameCaseInsensitive);
    Assert(options.RespectRequiredConstructorParameters);

    var schema = AgentAccessObservationVersion.Schema;
    AssertJsonRejected(
        $"{{\"nativeWindowHandle\":42,\"nativeWindowHandle\":43,\"schemaVersion\":\"{schema}\"}}",
        options);
    AssertJsonRejected(
        $"{{\"NativeWindowHandle\":42,\"schemaVersion\":\"{schema}\"}}",
        options);
    AssertJsonRejected(
        $"{{\"schemaVersion\":\"{schema}\"}}",
        options);
}

static void IdempotencyPreflightReportsInProgress()
{
    var store = new BoundedIdempotencyStore();
    var now = DateTimeOffset.UtcNow;
    const string key = "duplicate-key-0001";
    var started = store.Begin("client", key, "digest", now);
    var inspected = SecureApiValidation.InspectIdempotencyPreflight(
        store,
        "client",
        key,
        "digest",
        now);
    Assert(started.Status == IdempotencyBeginStatus.Started);
    Assert(inspected.Status == IdempotencyBeginStatus.InProgress);
}

static void ProviderRegistryInterfaceResolvesToFacadeAuthority()
{
    var services = new ServiceCollection();
    var legacyMirror = new UiaElementRegistry();
    legacyMirror.PublishExternal("legacy-snapshot", 3);
    services.AddSingleton(legacyMirror);
    services.AddSingleton(new UiaSnapshotOptions());
    services.AddAgentAccessObservation();

    var provider = services.BuildServiceProvider();
    try
    {
        var facade = provider.GetRequiredService<ProviderRuntimeFacade>();
        var registryState =
            provider.GetRequiredService<IUiActionRegistryState>();

        Assert(ReferenceEquals(facade, registryState));
        Assert(!ReferenceEquals(legacyMirror, registryState));
        registryState.Invalidate();
        Assert(legacyMirror.CurrentSnapshotId is null);
        Assert(legacyMirror.Count == 0);
    }
    finally
    {
        provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void CaptureTargetDriftInvalidatesWithoutPublishing()
{
    var store = SeededStore(out var baseline);
    var registry = new RecordingRegistryState();
    registry.Publish("provider-handle-mismatch", 1);
    var handleMismatch = Snapshot(
        handle: 43,
        processId: 7,
        snapshotId: "provider-handle-mismatch");

    var handleResult =
        ProviderSnapshotAdmission.TryCommitExpectedWindow(
            handleMismatch,
            expectedNativeWindowHandle: 42,
            expectedProcessId: 7,
            store,
            registry);

    Assert(handleResult.Status
        == ProviderSnapshotAdmissionStatus.TargetMismatch);
    Assert(handleResult.Diff is null);
    Assert(registry.InvalidationCount == 1);
    Assert(registry.CurrentSnapshotId is null);
    Assert(ReferenceEquals(store.Latest, baseline));
    Assert(store.Get(handleMismatch.Id) is null);

    registry.Publish("provider-process-mismatch", 1);
    var processMismatch = Snapshot(
        handle: 42,
        processId: 8,
        snapshotId: "provider-process-mismatch");
    var processResult =
        ProviderSnapshotAdmission.TryCommitExpectedWindow(
            processMismatch,
            expectedNativeWindowHandle: 42,
            expectedProcessId: 7,
            store,
            registry);

    Assert(processResult.Status
        == ProviderSnapshotAdmissionStatus.TargetMismatch);
    Assert(processResult.Diff is null);
    Assert(registry.InvalidationCount == 2);
    Assert(registry.CurrentSnapshotId is null);
    Assert(ReferenceEquals(store.Latest, baseline));
    Assert(store.Get(processMismatch.Id) is null);
}

static void PostActionTargetDriftInvalidatesWithoutPublishing()
{
    var store = SeededStore(out var baseline);
    var registry = new RecordingRegistryState();
    registry.Publish("post-action-mismatch", 1);
    var mismatchedVerification = Snapshot(
        handle: 42,
        processId: 8,
        snapshotId: "post-action-mismatch");

    var result = ProviderSnapshotAdmission.TryCommitExpectedWindow(
        mismatchedVerification,
        expectedNativeWindowHandle: 42,
        expectedProcessId: 7,
        store,
        registry);

    Assert(result.Status == ProviderSnapshotAdmissionStatus.TargetMismatch);
    Assert(result.Diff is null);
    Assert(registry.InvalidationCount == 1);
    Assert(registry.CurrentSnapshotId is null);
    Assert(ReferenceEquals(store.Latest, baseline));
    Assert(store.Get(mismatchedVerification.Id) is null);

    registry.Publish("scope-drift", 1);
    var scopeDrift = Snapshot(
        handle: 42,
        processId: 7,
        snapshotId: "scope-drift");
    var rejected = ProviderSnapshotAdmission.TryCommitExpectedWindow(
        scopeDrift,
        expectedNativeWindowHandle: 42,
        expectedProcessId: 7,
        store,
        registry,
        canCommit: _ => false);

    Assert(rejected.Status == ProviderSnapshotAdmissionStatus.Rejected);
    Assert(rejected.Diff is null);
    Assert(registry.InvalidationCount == 2);
    Assert(registry.CurrentSnapshotId is null);
    Assert(ReferenceEquals(store.Latest, baseline));
    Assert(store.Get(scopeDrift.Id) is null);
}

static InMemoryUiStateStore SeededStore(out UiSnapshot baseline)
{
    var store = new InMemoryUiStateStore(new SnapshotDiffer());
    baseline = Snapshot(
        handle: 42,
        processId: 7,
        snapshotId: "baseline");
    _ = store.Add(baseline);
    return store;
}

static void CaptureTargetRequiresExpectedIdentity()
{
    var snapshot = Snapshot(handle: 42, processId: 7);
    Assert(SecureApiValidation.IsExpectedWindow(snapshot, 42, 7));
    Assert(!SecureApiValidation.IsExpectedWindow(snapshot, 43, 7));
    Assert(!SecureApiValidation.IsExpectedWindow(snapshot, 42, 8));
}

static void CapturedTargetDriftIsDenied()
{
    using var fixture = new AuthorizationFixture();
    _ = fixture.Service.BootstrapOwner("owner");
    var client = fixture.Service.CreateClient(new CreateAgentAccessClientRequest("capture"));
    _ = fixture.Service.CreateGrant(new CreateAgentAccessGrantRequest(
        client.ClientId,
        AuthorizationEffect.Allow,
        AgentAccessCapability.SnapshotCapture
            | AgentAccessCapability.ObservationManage,
        new AgentAccessScope(
            ProcessNames: new[] { "Sample" },
            WindowTitlePatterns: new[] { "Authorized*" },
            NativeWindowHandles: new long[] { 42 })));
    var principal = Authenticate(fixture.Service, client);
    var now = DateTimeOffset.UtcNow;
    var enumerated = new AgentAccessTarget("Sample", "Authorized window", 42);
    var captured = Snapshot(handle: 42, title: "Retitled outside scope");

    Assert(SecureApiValidation.Evaluate(
        fixture.Service,
        principal,
        AgentAccessCapability.SnapshotCapture,
        enumerated,
        now).Allowed);
    Assert(!SecureApiValidation.Evaluate(
        fixture.Service,
        principal,
        AgentAccessCapability.SnapshotCapture,
        SecureAuthorization.SnapshotTarget(captured),
        now).Allowed);
    Assert(!SecureApiValidation.Evaluate(
        fixture.Service,
        principal,
        AgentAccessCapability.ObservationManage,
        SecureAuthorization.SnapshotTarget(captured),
        now).Allowed);
}

static void ElementSearchIsIndependent()
{
    using var fixture = new AuthorizationFixture();
    var credential = fixture.Service.BootstrapOwner("owner");
    var client = fixture.Service.CreateClient(new CreateAgentAccessClientRequest("search"));
    _ = fixture.Service.CreateGrant(new CreateAgentAccessGrantRequest(
        client.ClientId,
        AuthorizationEffect.Allow,
        AgentAccessCapability.ElementSearch,
        new AgentAccessScope(
            ProcessNames: new[] { "Sample" },
            Roles: new[] { "button" })));
    var principal = Authenticate(fixture.Service, client);
    var snapshot = Snapshot(handle: 42);

    Assert(SecureApiValidation.HasElementSearchAccess(
        fixture.Service,
        principal,
        snapshot,
        DateTimeOffset.UtcNow));
    Assert(SecureApiValidation.FilterAuthorizedElements(
        fixture.Service,
        principal,
        snapshot,
        snapshot.Elements,
        10,
        DateTimeOffset.UtcNow).Length == 1);
    Assert(!SecureApiValidation.Evaluate(
        fixture.Service,
        principal,
        AgentAccessCapability.SnapshotRead,
        SecureAuthorization.SnapshotTarget(snapshot),
        DateTimeOffset.UtcNow).Allowed);

    GC.KeepAlive(credential.Secret);
}

static void ObservationAccessIsRevalidated()
{
    using var fixture = new AuthorizationFixture();
    _ = fixture.Service.BootstrapOwner("owner");
    var client = fixture.Service.CreateClient(new CreateAgentAccessClientRequest("observer"));
    var now = DateTimeOffset.UtcNow;
    var grant = fixture.Service.CreateGrant(new CreateAgentAccessGrantRequest(
        client.ClientId,
        AuthorizationEffect.Allow,
        AgentAccessCapability.ObservationManage,
        new AgentAccessScope(
            ProcessNames: new[] { "Sample" },
            WindowTitlePatterns: new[] { "Authorized*" },
            NativeWindowHandles: new long[] { 42 }),
        ExpiresAtUtc: now.AddMinutes(1)));
    var principal = Authenticate(fixture.Service, client);
    var context = new DefaultHttpContext();
    SecureApiContext.SetPrincipal(context, principal);
    var ownership = new SecureObservationOwnership();
    ownership.Bind(
        "session",
        client.ClientId,
        new AgentAccessTarget("Sample", "Authorized window", 42),
        processId: 1);
    var status = ObservationStatus();
    var current = new UiWindowCandidate(42, 1, "Sample", "Authorized window");
    var snapshot = Snapshot(42);

    Assert(SecureObservationEndpoints.CanAccessResolved(
        context,
        status,
        current,
        snapshot,
        ownership,
        fixture.Service,
        now));
    Assert(!SecureObservationEndpoints.CanAccessResolved(
        context,
        status,
        current with { Title = "Retitled outside scope" },
        snapshot,
        ownership,
        fixture.Service,
        now));
    Assert(!SecureObservationEndpoints.CanAccessResolved(
        context,
        status,
        current with { ProcessId = 2 },
        snapshot,
        ownership,
        fixture.Service,
        now));
    Assert(!SecureObservationEndpoints.CanAccessResolved(
        context,
        status,
        current,
        Snapshot(42, processId: 2),
        ownership,
        fixture.Service,
        now));
    Assert(SecureObservationEndpoints.CanAccessObservationSnapshot(
        context,
        "session",
        snapshot,
        ownership,
        fixture.Service,
        now));
    Assert(!SecureObservationEndpoints.CanAccessObservationSnapshot(
        context,
        "session",
        Snapshot(42, processId: 2),
        ownership,
        fixture.Service,
        now));
    Assert(!SecureObservationEndpoints.CanAccessResolved(
        context,
        status,
        current,
        snapshot,
        ownership,
        fixture.Service,
        now.AddMinutes(2)));
    Assert(fixture.Service.DeleteGrant(grant.GrantId));
    Assert(!SecureObservationEndpoints.CanAccessResolved(
        context,
        status,
        current,
        snapshot,
        ownership,
        fixture.Service,
        now));
}

static void ObservationTerminalDrainRetainsOwnership()
{
    using var fixture = new AuthorizationFixture();
    _ = fixture.Service.BootstrapOwner("owner");
    var ownerCredential = fixture.Service.CreateClient(
        new CreateAgentAccessClientRequest("observation-owner"));
    var otherCredential = fixture.Service.CreateClient(
        new CreateAgentAccessClientRequest("other-client"));
    foreach (var clientId in new[]
    {
        ownerCredential.ClientId,
        otherCredential.ClientId
    })
    {
        _ = fixture.Service.CreateGrant(new CreateAgentAccessGrantRequest(
            clientId,
            AuthorizationEffect.Allow,
            AgentAccessCapability.ObservationManage,
            new AgentAccessScope(
                ProcessNames: new[] { "Sample" },
                NativeWindowHandles: new long[] { 42 })));
    }

    var ownerContext = new DefaultHttpContext();
    SecureApiContext.SetPrincipal(
        ownerContext,
        Authenticate(fixture.Service, ownerCredential));
    var otherContext = new DefaultHttpContext();
    SecureApiContext.SetPrincipal(
        otherContext,
        Authenticate(fixture.Service, otherCredential));
    var ownership = new SecureObservationOwnership();
    ownership.Bind(
        "session",
        ownerCredential.ClientId,
        new AgentAccessTarget("Sample", "Authorized window", 42),
        processId: 1);
    var terminal = ObservationStatus() with
    {
        State = UiObservationSessionState.Stopped,
        EndedAtUtc = DateTimeOffset.UtcNow
    };
    var snapshot = Snapshot(42);
    var manager = new RetainedTerminalManager(terminal, snapshot);

    SecureObservationEndpoints.PruneOwnership(
        ownership,
        manager.List());
    Assert(SecureObservationEndpoints.CanAccessResolved(
        ownerContext,
        manager.GetStatus("session")!,
        currentWindow: null,
        manager.GetLatestSnapshot("session"),
        ownership,
        fixture.Service));
    var terminalEvents = manager.ReadEvents("session", 0, 200);
    Assert(terminalEvents.Events.Count == 1);
    Assert(terminalEvents.Events[0].Kind
        == UiObservationEventKind.SessionStopped);
    Assert(terminalEvents.NextAfterSequence == 1);
    Assert(SecureObservationEndpoints.CanAccessObservationSnapshot(
        ownerContext,
        "session",
        snapshot,
        ownership,
        fixture.Service));
    Assert(!SecureObservationEndpoints.CanAccessResolved(
        otherContext,
        terminal,
        currentWindow: null,
        snapshot,
        ownership,
        fixture.Service));

    manager.Expire();
    SecureObservationEndpoints.PruneOwnership(
        ownership,
        manager.List());
    Assert(manager.GetStatus("session") is null);
    Assert(!SecureObservationEndpoints.CanAccessResolved(
        ownerContext,
        terminal,
        currentWindow: null,
        snapshot,
        ownership,
        fixture.Service));
}

static void ProviderGenerationLossRetainsSecureContract()
{
    var terminal = ObservationStatus() with
    {
        State = UiObservationSessionState.Faulted,
        EndedAtUtc = DateTimeOffset.UtcNow,
        TerminalErrorCode = "PROVIDER_GENERATION_LOST",
        TerminalMessage =
            "The isolated provider generation ended. Start a new observation after provider recovery."
    };
    var manager = new RetainedTerminalManager(
        terminal,
        Snapshot(42),
        UiObservationEventKind.ProviderGenerationLost);
    var page = manager.ReadEvents("session", 0, 200);
    Assert(page.Events.Count == 1);
    var terminalEvent = page.Events[0];
    Assert(terminalEvent.Kind
        == UiObservationEventKind.ProviderGenerationLost);
    Assert(terminalEvent.State == UiObservationSessionState.Faulted);
    Assert(terminalEvent.ErrorCode == "PROVIDER_GENERATION_LOST");
    Assert(terminalEvent.Signals.SequenceEqual(
        new[] { UiObservationSignalKind.ProviderGenerationLost }));
    Assert(!page.Events.Any(item =>
        item.Kind == UiObservationEventKind.WindowLost
        || item.ErrorCode is "WINDOW_CLOSED" or "WINDOW_UNAVAILABLE"));

    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    SecureApiJson.Configure(options);
    var json = JsonSerializer.Serialize(page, options);
    Assert(json.Contains(
        "\"kind\":\"providerGenerationLost\"",
        StringComparison.Ordinal));
    Assert(json.Contains(
        "\"errorCode\":\"PROVIDER_GENERATION_LOST\"",
        StringComparison.Ordinal));
    Assert(json.Contains(
        $"\"schemaVersion\":\"{AgentAccessObservationVersion.Schema}\"",
        StringComparison.Ordinal));
}

static void AdminRejectsUnknownOptions()
{
    var storePath = Path.Combine(
        Path.GetTempPath(),
        $"agentaccess-admin-unknown-{Guid.NewGuid():N}.json");
    var result = RunAdmin("path", "--strore", storePath);
    Assert(result.ExitCode != 0);
    Assert(result.Error.Contains("not valid", StringComparison.Ordinal));
    Assert(!File.Exists(storePath));
    Assert(!File.Exists(storePath + ".lock"));
}

static void AdminRejectsEmptyScopeEntries()
{
    var directory = Path.Combine(
        Path.GetTempPath(),
        $"agentaccess-admin-empty-scope-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    try
    {
        var storePath = Path.Combine(directory, "authorization.json");
        var bootstrap = RunAdmin(
            "bootstrap",
            "--name",
            "owner",
            "--store",
            storePath);
        Assert(bootstrap.ExitCode == 0);

        var result = RunAdmin(
            "grant",
            "--client",
            "missing-client",
            "--capabilities",
            "SnapshotRead",
            "--process",
            "Sample,,Other",
            "--store",
            storePath);
        Assert(result.ExitCode != 0);
        Assert(result.Error.Contains(
            "--process must not contain empty entries",
            StringComparison.Ordinal));
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void AdminRejectsCorruptStore()
{
    var directory = Path.Combine(
        Path.GetTempPath(),
        $"agentaccess-admin-corrupt-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    try
    {
        var storePath = Path.Combine(directory, "authorization.json");
        File.WriteAllText(storePath, "{not-json");
        var result = RunAdmin("list", "--store", storePath);
        Assert(result.ExitCode != 0);
        Assert(result.Error.StartsWith(
            "AgentAccess admin error:",
            StringComparison.Ordinal));
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void AdminHelpDoesNotOpenStore()
{
    var result = RunAdmin("help");
    Assert(result.ExitCode == 0);
    Assert(result.Output.Contains("AgentAccess.Admin", StringComparison.Ordinal));

    var source = File.ReadAllText(Path.Combine(
        RepositoryRoot(),
        "src",
        "AgentAccess.Admin",
        "Program.cs"));
    var helpGuard = source.IndexOf(
        "if (command is \"help\"",
        StringComparison.Ordinal);
    var storeOpen = source.IndexOf(
        "new JsonAuthorizationStore",
        StringComparison.Ordinal);
    Assert(helpGuard >= 0 && helpGuard < storeOpen);
}

static void ApprovalDeskLayoutIsResponsive()
{
    var xaml = File.ReadAllText(Path.Combine(
        RepositoryRoot(),
        "src",
        "AgentAccess.ApprovalDesk",
        "MainWindow.xaml"));
    Assert(xaml.Contains("MinWidth=\"780\"", StringComparison.Ordinal));
    Assert(xaml.Contains("Width=\"2*\" MinWidth=\"120\"", StringComparison.Ordinal));
    Assert(!xaml.Contains("<ColumnDefinition Width=\"250\"", StringComparison.Ordinal));
    Assert(!xaml.Contains("<ColumnDefinition Width=\"240\"", StringComparison.Ordinal));
    Assert(!xaml.Contains("<ColumnDefinition Width=\"220\"", StringComparison.Ordinal));
}

static AgentAccessPrincipal Authenticate(
    AgentAccessAuthorizationService service,
    AgentAccessIssuedCredential credential) =>
    service.Authenticate(
        credential.ClientId,
        credential.Secret,
        DateTimeOffset.UtcNow)
    ?? throw new InvalidOperationException("Client authentication failed.");

static UiObservationSessionStatus ObservationStatus() => new(
    "session",
    42,
    DateTimeOffset.UtcNow,
    null,
    UiObservationSessionState.Running,
    "snapshot",
    1,
    1,
    1,
    new UiObservationMetrics(0, 0, 0, 1, 1, 0, 0, 0, null, null, null, 1, false),
    null,
    null);

static UiSnapshot Snapshot(
    long handle,
    string title = "Authorized window",
    int processId = 1,
    string snapshotId = "snapshot")
{
    var element = new UiElement(
        "element",
        null,
        "button",
        "Synthetic button",
        null,
        "button-id",
        "Button",
        "WPF",
        "button",
        new UiBounds(0, 0, 10, 10),
        new UiElementState(true, false, false, true, false, false),
        Array.Empty<string>(),
        Array.Empty<UiActionKind>(),
        Array.Empty<string>(),
        0,
        processId,
        handle,
        Array.Empty<int>(),
        "fingerprint");
    return new UiSnapshot(
        snapshotId,
        DateTimeOffset.UtcNow,
        new UiWindow("element", title, processId, "Sample", handle),
        null,
        new[] { element },
        false,
        4,
        100);
}

static void AssertJsonRejected(
    string json,
    JsonSerializerOptions options)
{
    try
    {
        _ = JsonSerializer.Deserialize<UiObservationStartRequest>(json, options);
    }
    catch (JsonException)
    {
        return;
    }

    throw new InvalidOperationException("Strict HTTP JSON accepted an ambiguous request.");
}

static (int ExitCode, string Output, string Error) RunAdmin(params string[] arguments)
{
    var adminDll = Path.Combine(
        RepositoryRoot(),
        "src",
        "AgentAccess.Admin",
        "bin",
        "Release",
        "net10.0",
        "AgentAccess.Admin.dll");
    var start = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        WorkingDirectory = RepositoryRoot()
    };
    start.ArgumentList.Add(adminDll);
    foreach (var argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }

    using var process = Process.Start(start)
        ?? throw new InvalidOperationException("Admin CLI process did not start.");
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    if (!process.WaitForExit(30_000))
    {
        process.Kill(entireProcessTree: true);
        throw new TimeoutException("Admin CLI regression process timed out.");
    }

    return (process.ExitCode, output, error);
}

static string RepositoryRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "AgentAccess.sln")))
        {
            return directory.FullName;
        }

        directory = directory.Parent;
    }

    throw new DirectoryNotFoundException("Repository root was not found.");
}

static void Assert(bool condition)
{
    if (!condition)
    {
        throw new InvalidOperationException("Assertion failed.");
    }
}

sealed class AuthorizationFixture : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"agentaccess-secure-surface-{Guid.NewGuid():N}");

    public AuthorizationFixture()
    {
        Directory.CreateDirectory(_directory);
        Service = new AgentAccessAuthorizationService(
            new JsonAuthorizationStore(Path.Combine(_directory, "authorization.json")));
    }

    public AgentAccessAuthorizationService Service { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

sealed class RetainedTerminalManager : IUiObservationSessionManager
{
    private readonly UiObservationSessionStatus _status;
    private readonly UiSnapshot _snapshot;
    private readonly UiObservationEventPage _events;
    private bool _retained = true;

    public RetainedTerminalManager(
        UiObservationSessionStatus status,
        UiSnapshot snapshot,
        UiObservationEventKind terminalEventKind =
            UiObservationEventKind.SessionStopped)
    {
        _status = status;
        _snapshot = snapshot;
        var terminalEvent = new UiObservationEvent(
            1,
            status.SessionId,
            status.EndedAtUtc ?? DateTimeOffset.UtcNow,
            terminalEventKind,
            status.State,
            terminalEventKind
                == UiObservationEventKind.ProviderGenerationLost
                    ? new[]
                    {
                        UiObservationSignalKind.ProviderGenerationLost
                    }
                    : Array.Empty<UiObservationSignalKind>(),
            snapshot.Id,
            null,
            status.Metrics,
            status.TerminalErrorCode,
            status.TerminalMessage);
        _events = new UiObservationEventPage(
            status.SessionId,
            0,
            1,
            1,
            1,
            false,
            new[] { terminalEvent });
    }

    public void Expire() => _retained = false;

    public IReadOnlyList<UiObservationSessionStatus> List() =>
        _retained ? new[] { _status } : Array.Empty<UiObservationSessionStatus>();

    public UiObservationSessionStatus? GetStatus(string sessionId) =>
        IsRetained(sessionId) ? _status : null;

    public UiSnapshot? GetLatestSnapshot(string sessionId) =>
        IsRetained(sessionId) ? _snapshot : null;

    public UiSnapshot? GetSnapshot(string sessionId, string snapshotId) =>
        IsRetained(sessionId)
            && string.Equals(snapshotId, _snapshot.Id, StringComparison.Ordinal)
                ? _snapshot
                : null;

    public UiObservationEventPage ReadEvents(
        string sessionId,
        long afterSequence,
        int limit) =>
        IsRetained(sessionId) && afterSequence == 0 && limit > 0
            ? _events
            : throw new KeyNotFoundException();

    public Task<UiObservationEventPage> WaitForEventsAsync(
        string sessionId,
        long afterSequence,
        int limit,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ReadEvents(sessionId, afterSequence, limit));

    public bool RequestRefresh(string sessionId) => false;

    public Task<UiObservationSessionStatus> StartAsync(
        UiObservationStartRequest request,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<UiObservationSessionStatus?> StopAsync(
        string sessionId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(GetStatus(sessionId));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private bool IsRetained(string sessionId) =>
        _retained
        && string.Equals(sessionId, _status.SessionId, StringComparison.Ordinal);
}

sealed class RecordingRegistryState : IUiActionRegistryState
{
    public string? CurrentSnapshotId { get; private set; }

    public int Count { get; private set; }

    public int InvalidationCount { get; private set; }

    public void Publish(string snapshotId, int count)
    {
        CurrentSnapshotId = snapshotId;
        Count = count;
    }

    public void Invalidate()
    {
        InvalidationCount++;
        CurrentSnapshotId = null;
        Count = 0;
    }
}
