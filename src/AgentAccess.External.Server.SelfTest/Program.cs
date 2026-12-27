using System.Net;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentAccess.Authorization;
using AgentAccess.External.Client;
using AgentAccess.External.Protocol;
using AgentAccess.External.Server;

const string TestSid = "S-1-5-21-100-200-300-1001";
const string TestExecutable = @"C:\Program Files\AgentAccess\client.exe";
const string TestHash =
    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

if (args is ["--background-acceptance"])
{
    Environment.ExitCode = await ExternalRuntimeAcceptance.RunBackgroundOnlyAsync();
    return;
}
if (args is ["--runtime-acceptance"])
{
    Environment.ExitCode = await ExternalRuntimeAcceptance.RunAsync();
    return;
}
if (args is ["--application-measurement"])
{
    await RunApplicationMeasurementAsync();
    return;
}

var tests = new (string Name, Func<Task> Run)[]
{
    ("legacy store normalizes without binding", LegacyStoreNormalizesAsync),
    ("binding create and list", BindingCreateAndListAsync),
    ("binding match exact SID", BindingMatchSidAsync),
    ("binding rejects wrong SID", BindingRejectsWrongSidAsync),
    ("binding path match", BindingPathMatchAsync),
    ("binding path mismatch", BindingPathMismatchAsync),
    ("binding hash match", BindingHashMatchAsync),
    ("binding hash mismatch", BindingHashMismatchAsync),
    ("binding disable rejects", BindingDisableAsync),
    ("binding delete exact", BindingDeleteAsync),
    ("duplicate semantic binding rejected", DuplicateBindingAsync),
    ("unknown client rejected", UnknownClientAsync),
    ("invalid SID rejected", InvalidSidAsync),
    ("invalid hash rejected", InvalidHashAsync),
    ("past expiry rejected", PastExpiryAsync),
    ("options bounded", OptionsBoundedAsync),
    ("response bound fits frame", ResponseBoundFitsFrameAsync),
    ("gateway health bounded", HealthBoundedAsync),
    ("authorization revision guard", AuthorizationRevisionGuardAsync),
    ("process identity continuity", ProcessIdentityContinuityAsync),
    ("current-user ACL protected", PipeAclProtectedAsync),
    ("current-user ACL supports bounded concurrent instances", PipeAclConcurrentInstancesAsync),
    ("service route fixed", () => RouteAsync(
        ExternalOperation.ServiceInfo,
        new { },
        HttpMethod.Get,
        "/")),
    ("gateway health route fixed", () => RouteAsync(
        ExternalOperation.GatewayHealth,
        new { },
        HttpMethod.Get,
        "/v1/external/health")),
    ("provider health route fixed", () => RouteAsync(
        ExternalOperation.ProviderHealth,
        new { },
        HttpMethod.Get,
        "/v1/provider/health")),
    ("windows route fixed", () => RouteAsync(
        ExternalOperation.WindowsList,
        new { },
        HttpMethod.Get,
        "/v1/windows")),
    ("capture handle route fixed", () => RouteAsync(
        ExternalOperation.SnapshotCaptureHandle,
        new { nativeWindowHandle = 123L },
        HttpMethod.Post,
        "/v1/snapshots/window/123")),
    ("capture match route encoded", () => RouteAsync(
        ExternalOperation.SnapshotCaptureMatch,
        new { title = "A B", process = "sample" },
        HttpMethod.Post,
        "/v1/snapshots/match?title=A%20B&process=sample")),
    ("snapshot list route bounded", () => RouteAsync(
        ExternalOperation.SnapshotsList,
        new { limit = 25 },
        HttpMethod.Get,
        "/v1/snapshots?limit=25")),
    ("latest snapshot route fixed", () => RouteAsync(
        ExternalOperation.SnapshotLatest,
        new { },
        HttpMethod.Get,
        "/v1/snapshots/latest")),
    ("snapshot route fixed", () => RouteAsync(
        ExternalOperation.SnapshotGet,
        new { snapshotId = "snapshot_1" },
        HttpMethod.Get,
        "/v1/snapshots/snapshot_1")),
    ("tree route fixed", () => RouteAsync(
        ExternalOperation.SnapshotTree,
        new { snapshotId = "snapshot_1" },
        HttpMethod.Get,
        "/v1/snapshots/snapshot_1/tree")),
    ("element route fixed", () => RouteAsync(
        ExternalOperation.SnapshotElement,
        new { snapshotId = "snapshot_1", elementId = "element_1" },
        HttpMethod.Get,
        "/v1/snapshots/snapshot_1/elements/element_1")),
    ("observation status route fixed", () => RouteAsync(
        ExternalOperation.ObservationStatus,
        new { sessionId = "session_1" },
        HttpMethod.Get,
        "/v1/observations/session_1")),
    ("observation events use 64-bit cursor", () => RouteAsync(
        ExternalOperation.ObservationEvents,
        new { sessionId = "session_1", after = 3_000_000_000L, limit = 50 },
        HttpMethod.Get,
        "/v1/observations/session_1/events?after=3000000000&limit=50")),
    ("observation refresh route fixed", () => RouteAsync(
        ExternalOperation.ObservationRefresh,
        new { sessionId = "session_1" },
        HttpMethod.Post,
        "/v1/observations/session_1/refresh")),
    ("approval route fixed", () => RouteAsync(
        ExternalOperation.ApprovalGet,
        new { approvalId = "approval_1" },
        HttpMethod.Get,
        "/v1/authorization/approvals/approval_1")),
    ("credentials injected only as fixed headers", CredentialsInjectedAsync),
    ("idempotency only on action execute", IdempotencyForwardedAsync),
    ("external action switch enforced", ActionsDisabledAsync),
    ("action requires idempotency", ActionRequiresIdempotencyAsync),
    ("unknown payload member rejected", UnknownPayloadRejectedAsync),
    ("match requires selector", MatchRequiresSelectorAsync),
    ("non-json upstream rejected", NonJsonRejectedAsync),
    ("oversized upstream rejected before allocation", OversizedResponseRejectedAsync),
    ("plain text wrapped in JSON", PlainTextWrappedAsync),
    ("empty no-content response wrapped as JSON null", EmptyNoContentWrappedAsync)
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures.Add($"{test.Name}: {ex.Message}");
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

var transportFailureCount =
    await ExternalClientTransportSelfTests.RunAsync();
var totalTests = tests.Length + ExternalClientTransportSelfTests.TestCount;
var totalFailures = failures.Count + transportFailureCount;
Console.WriteLine(
    $"External server self-tests: {totalTests - totalFailures}/{totalTests} passed");
if (totalFailures != 0)
{
    Environment.ExitCode = 1;
}

static async Task LegacyStoreNormalizesAsync()
{
    using var fixture = BindingFixture.Create();
    var root = JsonNode.Parse(await File.ReadAllTextAsync(fixture.Path))!
        .AsObject();
    root["schemaVersion"] =
        AgentAccessAuthorizationVersion.LegacyStoreSchema;
    root.Remove("windowsIdentityBindings");
    await File.WriteAllTextAsync(
        fixture.Path,
        root.ToJsonString(AuthorizationJson.CreateOptions(true)));
    var reloaded = new JsonAuthorizationStore(fixture.Path).Snapshot();
    Equal(
        AgentAccessAuthorizationVersion.StoreSchema,
        reloaded.SchemaVersion);
    Equal(0, reloaded.WindowsIdentityBindings!.Count);
    True(reloaded.Clients.Count > 0);
}

static Task BindingCreateAndListAsync()
{
    using var fixture = BindingFixture.Create();
    var binding = fixture.CreateBinding(TestSid);
    Equal(1, fixture.Service.ListWindowsIdentityBindings().Count);
    Equal(binding.BindingId,
        fixture.Service.ListWindowsIdentityBindings(
            fixture.Credential.ClientId).Single().BindingId);
    return Task.CompletedTask;
}

static Task BindingMatchSidAsync()
{
    using var fixture = BindingFixture.Create();
    var binding = fixture.CreateBinding(TestSid);
    var decision = fixture.Match(TestSid);
    True(decision.Allowed);
    Equal(binding.BindingId, decision.BindingId);
    return Task.CompletedTask;
}

static Task BindingRejectsWrongSidAsync()
{
    using var fixture = BindingFixture.Create();
    fixture.CreateBinding(TestSid);
    False(fixture.Match("S-1-5-21-100-200-300-1002").Allowed);
    return Task.CompletedTask;
}

static Task BindingPathMatchAsync()
{
    using var fixture = BindingFixture.Create();
    fixture.CreateBinding(TestSid, TestExecutable);
    True(fixture.Match(TestSid, TestExecutable).Allowed);
    return Task.CompletedTask;
}

static Task BindingPathMismatchAsync()
{
    using var fixture = BindingFixture.Create();
    fixture.CreateBinding(TestSid, TestExecutable);
    False(fixture.Match(
        TestSid,
        @"C:\Program Files\AgentAccess\other.exe").Allowed);
    return Task.CompletedTask;
}

static Task BindingHashMatchAsync()
{
    using var fixture = BindingFixture.Create();
    fixture.CreateBinding(TestSid, TestExecutable, TestHash);
    True(fixture.Match(TestSid, TestExecutable, TestHash).Allowed);
    return Task.CompletedTask;
}

static Task BindingHashMismatchAsync()
{
    using var fixture = BindingFixture.Create();
    fixture.CreateBinding(TestSid, TestExecutable, TestHash);
    False(fixture.Match(
        TestSid,
        TestExecutable,
        new string('b', 64)).Allowed);
    return Task.CompletedTask;
}

static Task BindingDisableAsync()
{
    using var fixture = BindingFixture.Create();
    var binding = fixture.CreateBinding(TestSid);
    fixture.Service.DisableWindowsIdentityBinding(
        binding.BindingId,
        DateTimeOffset.UtcNow);
    False(fixture.Match(TestSid).Allowed);
    return Task.CompletedTask;
}

static Task BindingDeleteAsync()
{
    using var fixture = BindingFixture.Create();
    var first = fixture.CreateBinding(TestSid);
    var second = fixture.CreateBinding(
        "S-1-5-21-100-200-300-1002");
    True(fixture.Service.DeleteWindowsIdentityBinding(
        first.BindingId));
    Equal(second.BindingId,
        fixture.Service.ListWindowsIdentityBindings().Single().BindingId);
    return Task.CompletedTask;
}

static Task DuplicateBindingAsync()
{
    using var fixture = BindingFixture.Create();
    fixture.CreateBinding(TestSid);
    Throws<InvalidOperationException>(() =>
        fixture.CreateBinding(TestSid));
    return Task.CompletedTask;
}

static Task UnknownClientAsync()
{
    using var fixture = BindingFixture.Create();
    Throws<KeyNotFoundException>(() =>
        fixture.Service.CreateWindowsIdentityBinding(
            new CreateAgentAccessWindowsIdentityBindingRequest(
                "client_00000000000000000000000000000000",
                TestSid)));
    return Task.CompletedTask;
}

static Task InvalidSidAsync()
{
    using var fixture = BindingFixture.Create();
    Throws<ArgumentException>(() =>
        fixture.CreateBinding("not-a-sid"));
    return Task.CompletedTask;
}

static Task InvalidHashAsync()
{
    using var fixture = BindingFixture.Create();
    Throws<ArgumentException>(() =>
        fixture.CreateBinding(TestSid, TestExecutable, "bad"));
    return Task.CompletedTask;
}

static Task PastExpiryAsync()
{
    using var fixture = BindingFixture.Create();
    Throws<ArgumentOutOfRangeException>(() =>
        fixture.Service.CreateWindowsIdentityBinding(
            new CreateAgentAccessWindowsIdentityBindingRequest(
                fixture.Credential.ClientId,
                TestSid,
                ExpiresAtUtc: DateTimeOffset.UtcNow.AddSeconds(-1))));
    return Task.CompletedTask;
}

static Task OptionsBoundedAsync()
{
    _ = Options();
    Throws<ArgumentException>(() =>
        (Options() with { MaximumConnections = 0 }).Validate());
    Throws<ArgumentException>(() =>
        (Options() with
        {
            SecureApiBaseAddress = new Uri("https://example.com")
        }).Validate());
    Throws<ArgumentException>(() =>
        (Options() with
        {
            SecureApiBaseAddress = new Uri("ftp://127.0.0.1/")
        }).Validate());
    return Task.CompletedTask;
}

static Task ResponseBoundFitsFrameAsync()
{
    Throws<ArgumentException>(() =>
        (Options() with
        {
            MaximumFrameBytes = 4096,
            MaximumResponseBytes = 3072
        }).Validate());
    _ = (Options() with
    {
        MaximumFrameBytes = 4096,
        MaximumResponseBytes = 2048
    }).Validate();
    return Task.CompletedTask;
}

static Task HealthBoundedAsync()
{
    using var fixture = BindingFixture.Create();
    var health = new ExternalGatewayHealth(
        Options(),
        fixture.Service);
    health.SetState("running");
    health.ConnectionAccepted();
    health.RequestCompleted();
    health.RequestTimedOut();
    var snapshot = health.Snapshot();
    Equal("running", snapshot.State);
    Equal(fixture.Service.Snapshot().Revision,
        snapshot.AuthorizationRevision);
    Equal(1, snapshot.ActiveConnections);
    Equal(1L, snapshot.AcceptedConnections);
    Equal(1L, snapshot.Requests);
    Equal(1L, snapshot.Timeouts);
    Equal(Options().MaximumResponseBytes,
        snapshot.MaximumResponseBytes);
    health.ConnectionClosed();
    Equal(0, health.Snapshot().ActiveConnections);
    return Task.CompletedTask;
}

static Task AuthorizationRevisionGuardAsync()
{
    ExternalGatewaySessionGuards.EnsureAuthorizationRevision(7, 7);
    ExpectCode(
        () => ExternalGatewaySessionGuards
            .EnsureAuthorizationRevision(7, 8),
        "EXTERNAL_AUTHORIZATION_REVISION_CHANGED");
    return Task.CompletedTask;
}

static Task ProcessIdentityContinuityAsync()
{
    var expected = Identity(TestHash);
    ExternalGatewaySessionGuards.EnsureIdentityContinuity(
        expected,
        Identity(TestHash));
    ExpectCode(
        () => ExternalGatewaySessionGuards.EnsureIdentityContinuity(
            expected,
            Identity(new string('b', 64))),
        "EXTERNAL_IDENTITY_CHANGED");
    ExpectCode(
        () => ExternalGatewaySessionGuards.EnsureIdentityContinuity(
            expected,
            Identity(TestHash) with { ProcessId = 4321 }),
        "EXTERNAL_IDENTITY_CHANGED");
    return Task.CompletedTask;
}

static Task PipeAclProtectedAsync()
{
    var options = Options() with
    {
        PipeName = "agentaccess-test-" + Guid.NewGuid().ToString("N")
    };
    var factory = new ExternalNamedPipeFactory(options);
    using var pipe = factory.Create();
    var security = pipe.GetAccessControl();
    True(security.AreAccessRulesProtected);
    var owner = security.GetOwner(typeof(SecurityIdentifier))
        as SecurityIdentifier;
    Equal(factory.CurrentUserSid, owner?.Value);
    var rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier))
        .Cast<PipeAccessRule>()
        .ToArray();
    True(rules.Any(rule =>
        rule.AccessControlType == AccessControlType.Allow
        && rule.IdentityReference.Value == factory.CurrentUserSid));
    False(rules.Any(rule =>
        rule.AccessControlType == AccessControlType.Allow
        && rule.IdentityReference.Value ==
            new SecurityIdentifier(
                WellKnownSidType.WorldSid,
                null).Value));
    return Task.CompletedTask;
}

static Task PipeAclConcurrentInstancesAsync()
{
    var options = Options() with
    {
        PipeName = "agentaccess-test-" + Guid.NewGuid().ToString("N")
    };
    var factory = new ExternalNamedPipeFactory(options);
    using var first = factory.Create();
    NamedPipeServerStream second;
    try
    {
        second = factory.Create();
    }
    catch (Exception ex)
    {
        throw new InvalidOperationException(
            "second-create:" + ex.GetType().Name);
    }
    using (second)
    {
        Equal(PipeTransmissionMode.Byte, first.TransmissionMode);
        Equal(PipeTransmissionMode.Byte, second.TransmissionMode);
        True(first.GetAccessControl().AreAccessRulesProtected);
        True(second.GetAccessControl().AreAccessRulesProtected);
    }
    return Task.CompletedTask;
}

static async Task RouteAsync(
    ExternalOperation operation,
    object payload,
    HttpMethod expectedMethod,
    string expectedPath)
{
    var capture = new CapturingHandler();
    using var client = new HttpClient(capture)
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var mapper = new ExternalGatewayRouteMapper(Options());
    _ = await mapper.ForwardAsync(
        Envelope(operation, payload),
        Session(),
        client,
        CancellationToken.None);
    Equal(expectedMethod, capture.Method);
    Equal(expectedPath, capture.PathAndQuery);
}

static async Task RunApplicationMeasurementAsync()
{
    const int warmupIterations = 200;
    const int measuredIterations = 2_000;
    using var client = new HttpClient(new MeasurementHandler())
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var mapper = new ExternalGatewayRouteMapper(Options());
    var envelope = Envelope(ExternalOperation.WindowsList, new { });
    var session = Session();
    for (var index = 0; index < warmupIterations; index++)
    {
        _ = await mapper.ForwardAsync(
            envelope,
            session,
            client,
            CancellationToken.None);
    }

    var samples = new double[measuredIterations];
    for (var index = 0; index < measuredIterations; index++)
    {
        var started = Stopwatch.GetTimestamp();
        _ = await mapper.ForwardAsync(
            envelope,
            session,
            client,
            CancellationToken.None);
        samples[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }
    Array.Sort(samples);
    var result = new
    {
        kind = "in-process-fixed-route-forwarding",
        warmupIterations,
        measuredIterations,
        operationCount = Enum.GetValues<ExternalOperation>().Length,
        medianMilliseconds = samples[measuredIterations / 2],
        p95Milliseconds = samples[(int)(measuredIterations * 0.95) - 1],
        maximumMilliseconds = samples[^1]
    };
    Console.WriteLine(JsonSerializer.Serialize(result));
}

static async Task CredentialsInjectedAsync()
{
    var capture = new CapturingHandler();
    using var client = new HttpClient(capture)
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var mapper = new ExternalGatewayRouteMapper(Options());
    _ = await mapper.ForwardAsync(
        Envelope(ExternalOperation.WindowsList, new { }),
        Session(),
        client,
        CancellationToken.None);
    Equal("client_test", capture.Headers["X-AgentAccess-Client-Id"]);
    Equal("secret_test", capture.Headers["X-AgentAccess-Client-Secret"]);
    False(capture.Headers.ContainsKey("Idempotency-Key"));
}

static async Task IdempotencyForwardedAsync()
{
    var capture = new CapturingHandler();
    using var client = new HttpClient(capture)
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var mapper = new ExternalGatewayRouteMapper(
        Options(actionsEnabled: true));
    var envelope = Envelope(
        ExternalOperation.ActionExecute,
        ActionPayload()) with
    { IdempotencyKey = "idem_1" };
    _ = await mapper.ForwardAsync(
        envelope,
        Session(),
        client,
        CancellationToken.None);
    Equal("idem_1", capture.Headers["Idempotency-Key"]);
}

static async Task ActionsDisabledAsync()
{
    var mapper = new ExternalGatewayRouteMapper(Options());
    using var client = Client();
    await ThrowsCodeAsync(
        () => mapper.ForwardAsync(
            Envelope(
                ExternalOperation.ActionExecute,
                ActionPayload()) with
            { IdempotencyKey = "idem_1" },
            Session(),
            client,
            CancellationToken.None),
        "EXTERNAL_ACTIONS_DISABLED");
}

static async Task ActionRequiresIdempotencyAsync()
{
    var mapper = new ExternalGatewayRouteMapper(
        Options(actionsEnabled: true));
    using var client = Client();
    await ThrowsCodeAsync(
        () => mapper.ForwardAsync(
            Envelope(
                ExternalOperation.ActionExecute,
                ActionPayload()),
            Session(),
            client,
            CancellationToken.None),
        "EXTERNAL_IDEMPOTENCY_REQUIRED");
}

static object ActionPayload() => new
{
    schemaVersion = "1.1",
    action = new
    {
        snapshotId = "snapshot_1",
        elementId = "element_1",
        action = "invoke",
        confirmed = true,
        schemaVersion = "1.0"
    }
};

static async Task UnknownPayloadRejectedAsync()
{
    var mapper = new ExternalGatewayRouteMapper(Options());
    using var client = Client();
    await ThrowsCodeAsync(
        () => mapper.ForwardAsync(
            Envelope(
                ExternalOperation.SnapshotCaptureHandle,
                new { nativeWindowHandle = 1, url = "https://example.com" }),
            Session(),
            client,
            CancellationToken.None),
        "EXTERNAL_PAYLOAD_INVALID");
}

static async Task MatchRequiresSelectorAsync()
{
    var mapper = new ExternalGatewayRouteMapper(Options());
    using var client = Client();
    await ThrowsCodeAsync(
        () => mapper.ForwardAsync(
            Envelope(ExternalOperation.SnapshotCaptureMatch, new { }),
            Session(),
            client,
            CancellationToken.None),
        "EXTERNAL_PAYLOAD_INVALID");
}

static async Task NonJsonRejectedAsync()
{
    var handler = new CapturingHandler(
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3])
            {
                Headers =
                {
                    ContentType = new System.Net.Http.Headers
                        .MediaTypeHeaderValue("application/octet-stream")
                }
            }
        });
    using var client = new HttpClient(handler)
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var mapper = new ExternalGatewayRouteMapper(Options());
    await ThrowsCodeAsync(
        () => mapper.ForwardAsync(
            Envelope(ExternalOperation.WindowsList, new { }),
            Session(),
            client,
            CancellationToken.None),
        "EXTERNAL_UPSTREAM_CONTENT_TYPE_INVALID");
}

static async Task OversizedResponseRejectedAsync()
{
    var handler = new CapturingHandler(
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    value = new string('x', 4096)
                }),
                Encoding.UTF8,
                "application/json")
        });
    using var client = new HttpClient(handler)
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var mapper = new ExternalGatewayRouteMapper(
        Options() with { MaximumResponseBytes = 1024 });
    await ThrowsCodeAsync(
        () => mapper.ForwardAsync(
            Envelope(ExternalOperation.WindowsList, new { }),
            Session(),
            client,
            CancellationToken.None),
        "EXTERNAL_UPSTREAM_RESPONSE_TOO_LARGE");
}

static async Task PlainTextWrappedAsync()
{
    var handler = new CapturingHandler(
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "tree",
                Encoding.UTF8,
                "text/plain")
        });
    using var client = new HttpClient(handler)
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var result = await new ExternalGatewayRouteMapper(Options())
        .ForwardAsync(
            Envelope(
                ExternalOperation.SnapshotTree,
                new { snapshotId = "snapshot_1" }),
            Session(),
            client,
            CancellationToken.None);
    Equal("tree", result.Body.GetProperty("text").GetString());
}

static async Task EmptyNoContentWrappedAsync()
{
    var handler = new CapturingHandler(
        new HttpResponseMessage(HttpStatusCode.NoContent));
    using var client = new HttpClient(handler)
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };
    var result = await new ExternalGatewayRouteMapper(Options())
        .ForwardAsync(
            Envelope(
                ExternalOperation.ObservationStop,
                new { sessionId = "session_1" }),
            Session(),
            client,
            CancellationToken.None);
    Equal(204, result.StatusCode);
    Equal(JsonValueKind.Null, result.Body.ValueKind);
}

static ExternalGatewayOptions Options(bool actionsEnabled = false) =>
    new ExternalGatewayOptions(
        true,
        "agentaccess-external-test",
        new Uri("http://127.0.0.1:8766/"),
        actionsEnabled,
        RequestTimeout: TimeSpan.FromSeconds(5),
        IdleTimeout: TimeSpan.FromSeconds(30),
        ConnectionLifetime: TimeSpan.FromMinutes(5)).Validate();

static ExternalEnvelope Envelope(
    ExternalOperation operation,
    object payload) =>
    ExternalEnvelope.Create(
        ExternalMessageKind.Request,
        ExternalRequestId.New(),
        operation,
        payload,
        "session_test");

static ExternalGatewaySession Session() =>
    new(
        "session_test",
        new AgentAccessPrincipal(
            "client_test",
            "test",
            new AgentAccessClientLimits(),
            DateTimeOffset.UtcNow),
        "secret_test",
        "binding_test",
        AuthorizationRevision: 1,
        Identity(TestHash),
        DateTimeOffset.UtcNow.AddMinutes(1));

static ExternalObservedWindowsIdentity Identity(string hash) =>
    new(
        TestSid,
        1234,
        DateTime.UnixEpoch,
        TestExecutable,
        hash);

static HttpClient Client() =>
    new(new CapturingHandler())
    {
        BaseAddress = new Uri("http://127.0.0.1:8766/")
    };

static void ExpectCode(Action action, string expectedCode)
{
    try
    {
        action();
        throw new InvalidOperationException(
            $"Expected '{expectedCode}'.");
    }
    catch (ExternalProtocolException ex)
    {
        Equal(expectedCode, ex.ErrorCode);
    }
}

static async Task ThrowsCodeAsync(
    Func<Task> action,
    string expectedCode)
{
    try
    {
        await action();
        throw new InvalidOperationException(
            $"Expected '{expectedCode}'.");
    }
    catch (ExternalProtocolException ex)
    {
        Equal(expectedCode, ex.ErrorCode);
    }
}

static void Throws<TException>(Action action)
    where TException : Exception
{
    try
    {
        action();
        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
    }
    catch (TException)
    {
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

sealed class BindingFixture : IDisposable
{
    private readonly string _root;

    private BindingFixture(
        string root,
        string path,
        AgentAccessAuthorizationService service,
        AgentAccessIssuedCredential credential)
    {
        _root = root;
        Path = path;
        Service = service;
        Credential = credential;
    }

    public string Path { get; }
    public AgentAccessAuthorizationService Service { get; }
    public AgentAccessIssuedCredential Credential { get; }

    public static BindingFixture Create()
    {
        var root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "agentaccess-external-server-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = System.IO.Path.Combine(root, "authorization.json");
        var service = new AgentAccessAuthorizationService(
            new JsonAuthorizationStore(path));
        var credential = service.BootstrapOwner("owner");
        return new BindingFixture(root, path, service, credential);
    }

    public AgentAccessWindowsIdentityBindingRecord CreateBinding(
        string sid,
        string? executablePath = null,
        string? executableSha256 = null) =>
        Service.CreateWindowsIdentityBinding(
            new CreateAgentAccessWindowsIdentityBindingRequest(
                Credential.ClientId,
                sid,
                executablePath,
                executableSha256));

    public AgentAccessWindowsIdentityDecision Match(
        string sid,
        string? executablePath = null,
        string? executableSha256 = null)
    {
        var principal = Service.Authenticate(
            Credential.ClientId,
            Credential.Secret,
            DateTimeOffset.UtcNow)
            ?? throw new InvalidOperationException("Authentication failed.");
        return Service.MatchWindowsIdentity(
            principal,
            new AgentAccessWindowsIdentityEvidence(
                sid,
                1234,
                executablePath,
                executableSha256),
            DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }
}

sealed class CapturingHandler : HttpMessageHandler
{
    private readonly HttpResponseMessage _response;

    public CapturingHandler(HttpResponseMessage? response = null)
    {
        _response = response
            ?? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{}",
                    Encoding.UTF8,
                    "application/json")
            };
    }

    public HttpMethod? Method { get; private set; }
    public string? PathAndQuery { get; private set; }
    public Dictionary<string, string> Headers { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Method = request.Method;
        PathAndQuery = request.RequestUri?.PathAndQuery;
        foreach (var header in request.Headers)
        {
            Headers[header.Key] = header.Value.Single();
        }

        return Task.FromResult(_response);
    }
}

sealed class MeasurementHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "{}",
                Encoding.UTF8,
                "application/json")
        });
}
