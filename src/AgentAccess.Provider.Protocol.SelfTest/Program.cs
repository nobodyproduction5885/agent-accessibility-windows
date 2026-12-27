using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;

var tests = new (string Name, Func<Task> Run)[]
{
    ("isolated action worker contracts", ActionWorkerContractTests.RunAsync),
    ("round trip", RoundTripAsync),
    ("multiple frames", MultipleFramesAsync),
    ("empty stream", EmptyStreamAsync),
    ("invalid magic", InvalidMagicAsync),
    ("invalid version", InvalidVersionAsync),
    ("invalid flags", InvalidFlagsAsync),
    ("negative length", NegativeLengthAsync),
    ("oversized length", OversizedLengthAsync),
    ("truncated header", TruncatedHeaderAsync),
    ("truncated payload", TruncatedPayloadAsync),
    ("malformed json", MalformedJsonAsync),
    ("unknown json member", UnknownMemberAsync),
    ("duplicate json member", DuplicateMemberAsync),
    ("numeric enum rejected", NumericEnumAsync),
    ("invalid request id", InvalidRequestIdAsync),
    ("invalid generation", InvalidGenerationAsync),
    ("invalid handshake", InvalidHandshakeAsync),
    ("event operation bounded", InvalidEventAsync),
    ("error code bounded", InvalidErrorCodeAsync),
    ("payload deserialization", PayloadAsync),
    ("capture bounds round trip", CaptureBoundsRoundTripAsync),
    ("capture bounds required", CaptureBoundsRequiredAsync),
    ("capture request example matches contract", CaptureRequestExampleAsync),
    ("capture registry mode matches operation", CaptureRegistryModeAsync),
    ("event drops remain session scoped", EventDropsRemainSessionScopedAsync),
    ("same-session concurrent drops are atomic", SameSessionConcurrentDropsAreAtomicAsync),
    ("window-close event bypasses ordinary capacity", WindowCloseBypassesCapacityAsync),
    ("window-close carries overtaken same-session loss", WindowCloseCarriesOvertakenLossAsync),
    ("window-close carries in-flight handler loss", WindowCloseCarriesInFlightLossAsync),
    ("event dropped count saturates", EventDroppedCountSaturatesAsync),
    ("event drop sessions are bounded", EventDropSessionsAreBoundedAsync),
    ("retired sessions leave fresh active capacity", RetiredSessionsLeaveFreshCapacityAsync),
    ("retired sessions consume late events without reuse", RetiredSessionConsumesLateEventAsync)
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

Console.WriteLine($"Provider protocol self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
if (failures.Count != 0)
{
    Environment.ExitCode = 1;
}

static ProviderEnvelope Sample(string requestId = "request_123") =>
    ProviderEnvelope.Create(
        ProviderMessageKind.Request,
        requestId,
        1,
        ProviderOperation.Ping,
        new { value = 1 });

static async Task RoundTripAsync()
{
    using var stream = new MemoryStream();
    await ProviderFrameCodec.WriteAsync(stream, Sample());
    stream.Position = 0;
    var value = await ProviderFrameCodec.ReadAsync(stream);
    Equal("request_123", value?.RequestId);
    Equal(ProviderOperation.Ping, value?.Operation);
}

static async Task MultipleFramesAsync()
{
    using var stream = new MemoryStream();
    await ProviderFrameCodec.WriteAsync(stream, Sample("one"));
    await ProviderFrameCodec.WriteAsync(stream, Sample("two"));
    stream.Position = 0;
    Equal("one", (await ProviderFrameCodec.ReadAsync(stream))?.RequestId);
    Equal("two", (await ProviderFrameCodec.ReadAsync(stream))?.RequestId);
}

static async Task EmptyStreamAsync()
{
    using var stream = new MemoryStream();
    Equal<ProviderEnvelope?>(null, await ProviderFrameCodec.ReadAsync(stream));
}

static Task InvalidMagicAsync() => ExpectProtocolAsync(
    Frame("{}", magic: 1),
    "PROVIDER_FRAME_MAGIC_INVALID");

static Task InvalidVersionAsync() => ExpectProtocolAsync(
    Frame("{}", version: 2),
    "PROVIDER_FRAME_VERSION_INVALID");

static Task InvalidFlagsAsync() => ExpectProtocolAsync(
    Frame("{}", flags: 1),
    "PROVIDER_FRAME_FLAGS_INVALID");

static Task NegativeLengthAsync() => ExpectProtocolAsync(
    Header(length: -1),
    "PROVIDER_FRAME_LENGTH_INVALID");

static Task OversizedLengthAsync() => ExpectProtocolAsync(
    Header(length: ProviderProtocolConstants.DefaultMaxFrameBytes + 1),
    "PROVIDER_FRAME_LENGTH_INVALID");

static Task TruncatedHeaderAsync() => ExpectProtocolAsync(
    new byte[] { 0x41 },
    "PROVIDER_FRAME_TRUNCATED");

static Task TruncatedPayloadAsync() => ExpectProtocolAsync(
    Header(length: 20).Concat(new byte[3]).ToArray(),
    "PROVIDER_FRAME_TRUNCATED");

static Task MalformedJsonAsync() => ExpectProtocolAsync(
    Frame("{"),
    "PROVIDER_FRAME_JSON_INVALID");

static Task UnknownMemberAsync() => ExpectProtocolAsync(
    Frame(EnvelopeJson(",\"unknown\":true")),
    "PROVIDER_FRAME_JSON_INVALID");

static Task DuplicateMemberAsync() => ExpectProtocolAsync(
    Frame(EnvelopeJson(",\"requestId\":\"duplicate\"")),
    "PROVIDER_FRAME_JSON_INVALID");

static Task NumericEnumAsync() => ExpectProtocolAsync(
    Frame(EnvelopeJson().Replace("\"request\"", "2", StringComparison.Ordinal)),
    "PROVIDER_FRAME_JSON_INVALID");

static Task InvalidRequestIdAsync()
{
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateEnvelope(
            Sample("invalid id")),
        "PROVIDER_REQUEST_ID_INVALID");
    return Task.CompletedTask;
}

static Task InvalidGenerationAsync()
{
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateEnvelope(
            Sample() with { Generation = 0 }),
        "PROVIDER_GENERATION_INVALID");
    return Task.CompletedTask;
}

static Task InvalidHandshakeAsync()
{
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateEnvelope(
            Sample() with
            {
                Kind = ProviderMessageKind.Hello,
                Operation = ProviderOperation.Ping,
                Nonce = null
            }),
        "PROVIDER_HANDSHAKE_INVALID");
    return Task.CompletedTask;
}

static Task InvalidEventAsync()
{
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateEnvelope(
            Sample() with
            {
                Kind = ProviderMessageKind.Event,
                Operation = ProviderOperation.Ping
            }),
        "PROVIDER_EVENT_INVALID");
    return Task.CompletedTask;
}

static Task InvalidErrorCodeAsync()
{
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateEnvelope(
            ProviderEnvelope.Error(
                "request",
                1,
                ProviderOperation.Ping,
                "lower-case",
                "error")),
        "PROVIDER_ERROR_CODE_INVALID");
    return Task.CompletedTask;
}

static Task PayloadAsync()
{
    var envelope = ProviderEnvelope.Create(
        ProviderMessageKind.Response,
        "request",
        1,
        ProviderOperation.Ping,
        new ProviderPingResponse(
            DateTimeOffset.UnixEpoch,
            12,
            1,
            0));
    var payload = ProviderJson.ReadPayload<ProviderPingResponse>(envelope);
    Equal(12, payload.WorkerProcessId);
    return Task.CompletedTask;
}

static Task CaptureBoundsRoundTripAsync()
{
    var envelope = ProviderEnvelope.Create(
        ProviderMessageKind.Request,
        "capture",
        1,
        ProviderOperation.CaptureWindow,
        new ProviderCaptureRequest(
            42,
            PublishActionRegistry: true,
            MaxDepth: 3,
            MaxElements: 25,
            MaxValueLength: 7));
    var payload = ProviderJson.ReadPayload<ProviderCaptureRequest>(envelope);
    Equal(42L, payload.NativeWindowHandle);
    Equal(true, payload.PublishActionRegistry);
    Equal(3, payload.MaxDepth);
    Equal(25, payload.MaxElements);
    Equal(7, payload.MaxValueLength);
    return Task.CompletedTask;
}

static Task CaptureBoundsRequiredAsync()
{
    var envelope = ProviderEnvelope.Create(
        ProviderMessageKind.Request,
        "capture",
        1,
        ProviderOperation.CaptureWindow,
        new
        {
            nativeWindowHandle = 42,
            publishActionRegistry = true,
            maxDepth = 3,
            maxElements = 25
        });
    ExpectProtocol(
        () => ProviderJson.ReadPayload<ProviderCaptureRequest>(envelope),
        "PROVIDER_PAYLOAD_INVALID");
    return Task.CompletedTask;
}

static Task CaptureRegistryModeAsync()
{
    ProviderProtocolValidator.ValidateCaptureMode(
        ProviderOperation.CaptureActiveWindow,
        publishActionRegistry: true);
    ProviderProtocolValidator.ValidateCaptureMode(
        ProviderOperation.CaptureWindow,
        publishActionRegistry: true);
    ProviderProtocolValidator.ValidateCaptureMode(
        ProviderOperation.CaptureObservationWindow,
        publishActionRegistry: false);
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateCaptureMode(
            ProviderOperation.CaptureWindow,
            publishActionRegistry: false),
        "PROVIDER_CAPTURE_MODE_INVALID");
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateCaptureMode(
            ProviderOperation.CaptureObservationWindow,
            publishActionRegistry: true),
        "PROVIDER_CAPTURE_MODE_INVALID");
    ExpectProtocol(
        () => ProviderProtocolValidator.ValidateCaptureMode(
            ProviderOperation.Ping,
            publishActionRegistry: false),
        "PROVIDER_CAPTURE_MODE_INVALID");
    return Task.CompletedTask;
}

static Task CaptureRequestExampleAsync()
{
    var path = Path.Combine(
        AppContext.BaseDirectory,
        "provider-capture-request.json");
    var envelope = JsonSerializer.Deserialize<ProviderEnvelope>(
        File.ReadAllText(path),
        ProviderJson.CreateOptions())
        ?? throw new InvalidOperationException(
            "The provider capture example deserialized to null.");
    ProviderProtocolValidator.ValidateEnvelope(envelope);
    var payload = ProviderJson.ReadPayload<ProviderCaptureRequest>(envelope);
    ProviderProtocolValidator.ValidateCaptureMode(
        envelope.Operation,
        payload.PublishActionRegistry);
    Equal(ProviderOperation.CaptureWindow, envelope.Operation);
    Equal(123456L, payload.NativeWindowHandle);
    Equal(true, payload.PublishActionRegistry);
    Equal(12, payload.MaxDepth);
    Equal(1200, payload.MaxElements);
    Equal(4000, payload.MaxValueLength);
    return Task.CompletedTask;
}

static async Task EventDropsRemainSessionScopedAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    Equal(true, queue.TryRegisterSession("session-a"));
    Equal(true, queue.TryRegisterSession("session-b"));
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "a-1"),
        ObservationPayload("session-a")));
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "a-2"),
        ObservationPayload("session-a")));
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-b", "b-1"),
        ObservationPayload("session-b")));
    _ = await ReadOneAsync(queue);

    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-b", "b-2"),
        ObservationPayload("session-b")));
    var sessionB = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal("session-b", sessionB.SessionId);
    Equal(1L, sessionB.DroppedBefore);

    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "a-3"),
        ObservationPayload("session-a")));
    var sessionA = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal("session-a", sessionA.SessionId);
    Equal(1L, sessionA.DroppedBefore);
    Equal(2L, queue.DroppedEvents);
    queue.Complete();
}

static async Task SameSessionConcurrentDropsAreAtomicAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    Equal(true, queue.TryRegisterSession("session-a"));
    var writes = Enumerable.Range(0, 100)
        .Select(index => Task.Run(() => queue.TryEnqueue(
            ObservationEvent("session-a", $"concurrent-{index}"),
            ObservationPayload("session-a"))))
        .ToArray();
    var results = await Task.WhenAll(writes);
    Equal(true, results.All(value => value));
    _ = await ReadOneAsync(queue);

    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "reported"),
        ObservationPayload("session-a")));
    var reported = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal(99L, reported.DroppedBefore);
    Equal(99L, queue.DroppedEvents);
    queue.Complete();
}

static async Task WindowCloseBypassesCapacityAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    Equal(true, queue.TryRegisterSession("session-a"));
    Equal(true, queue.TryRegisterSession("session-b"));
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "ordinary"),
        ObservationPayload("session-a")));
    var terminalPayload = ObservationPayload(
        "session-b",
        UiObservationSignalKind.WindowClosed);
    Equal(true, queue.TryEnqueue(
        ObservationEvent(
            "session-b",
            "terminal",
            UiObservationSignalKind.WindowClosed),
        terminalPayload));

    var first = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal("session-b", first.SessionId);
    Equal(UiObservationSignalKind.WindowClosed, first.Signal.Kind);
    var second = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal("session-a", second.SessionId);
    queue.Complete();
}

static async Task WindowCloseCarriesOvertakenLossAsync()
{
    var queue = new ProviderObservationEventQueue(2);
    Equal(true, queue.TryRegisterSession("session-a"));
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "ordinary"),
        ObservationPayload("session-a", droppedBefore: 3)));
    Equal(true, queue.TryEnqueue(
        ObservationEvent(
            "session-a",
            "terminal",
            UiObservationSignalKind.WindowClosed),
        ObservationPayload(
            "session-a",
            UiObservationSignalKind.WindowClosed)));

    var terminal = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal(UiObservationSignalKind.WindowClosed, terminal.Signal.Kind);
    Equal(4L, terminal.DroppedBefore);
    Equal(1L, queue.DroppedEvents);
    queue.Complete();
}

static async Task WindowCloseCarriesInFlightLossAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    Equal(true, queue.TryRegisterSession("session-a"));
    var ordinaryPayload = ObservationPayload("session-a");
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "ordinary"),
        ordinaryPayload));
    _ = await ReadOneAsync(queue);
    Equal(true, queue.TryEnqueue(
        ObservationEvent(
            "session-a",
            "terminal",
            UiObservationSignalKind.WindowClosed),
        ObservationPayload(
            "session-a",
            UiObservationSignalKind.WindowClosed)));
    Equal(true, queue.RecordUndelivered(ordinaryPayload));

    var terminal = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal(UiObservationSignalKind.WindowClosed, terminal.Signal.Kind);
    Equal(1L, terminal.DroppedBefore);
    Equal(1L, queue.DroppedEvents);
    queue.Complete();
}

static async Task EventDroppedCountSaturatesAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    Equal(true, queue.TryRegisterSession("session-a"));
    Equal(true, queue.TryRegisterSession("session-b"));
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "ordinary"),
        ObservationPayload("session-a")));
    var saturated = ObservationPayload(
        "session-b",
        droppedBefore: ProviderProtocolConstants
            .MaximumDroppedObservationSignals);
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-b", "dropped"),
        saturated));
    _ = await ReadOneAsync(queue);
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-b", "reported"),
        ObservationPayload("session-b")));
    var reported = ProviderJson.ReadPayload<
        ProviderObservationSignalEvent>(await ReadOneAsync(queue));
    Equal(
        ProviderProtocolConstants.MaximumDroppedObservationSignals,
        reported.DroppedBefore);
    queue.Complete();
}

static Task EventDropSessionsAreBoundedAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    for (var index = 0;
        index < ProviderProtocolConstants.MaximumObservationSessions;
        index++)
    {
        var sessionId = $"dropped-session-{index}";
        Equal(true, queue.TryRegisterSession(sessionId));
    }

    Equal(false, queue.TryRegisterSession("overflow-session"));
    queue.Complete();
    return Task.CompletedTask;
}

static Task RetiredSessionConsumesLateEventAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    Equal(true, queue.TryRegisterSession("session-a"));
    queue.RetireSession("session-a");
    Equal(false, queue.TryRegisterSession("session-a"));
    Equal(true, queue.TryEnqueue(
        ObservationEvent("session-a", "late"),
        ObservationPayload("session-a")));
    Equal(1L, queue.DroppedEvents);
    queue.Complete();
    return Task.CompletedTask;
}

static Task RetiredSessionsLeaveFreshCapacityAsync()
{
    var queue = new ProviderObservationEventQueue(1);
    for (var index = 0;
        index < ProviderProtocolConstants.MaximumObservationSessions * 2;
        index++)
    {
        var sessionId = $"retired-session-{index}";
        Equal(true, queue.TryRegisterSession(sessionId));
        queue.RetireSession(sessionId);
    }

    for (var index = 0;
        index < ProviderProtocolConstants.MaximumObservationSessions;
        index++)
    {
        Equal(true, queue.TryRegisterSession(
            $"fresh-session-{index}"));
    }

    Equal(false, queue.TryRegisterSession("active-overflow"));
    queue.Complete();
    return Task.CompletedTask;
}

static ProviderObservationSignalEvent ObservationPayload(
    string sessionId,
    UiObservationSignalKind kind = UiObservationSignalKind.PropertyChanged,
    long droppedBefore = 0) =>
    new(
        sessionId,
        new UiObservationSignal(kind, DateTimeOffset.UtcNow),
        droppedBefore);

static ProviderEnvelope ObservationEvent(
    string sessionId,
    string requestId,
    UiObservationSignalKind kind = UiObservationSignalKind.PropertyChanged) =>
    ProviderEnvelope.Create(
        ProviderMessageKind.Event,
        requestId,
        1,
        ProviderOperation.StartObservation,
        ObservationPayload(sessionId, kind));

static async Task<ProviderEnvelope> ReadOneAsync(
    ProviderObservationEventQueue queue)
{
    await using var reader = queue.ReadAllAsync().GetAsyncEnumerator();
    if (!await reader.MoveNextAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(2)))
    {
        throw new InvalidOperationException(
            "The provider event queue completed unexpectedly.");
    }

    return reader.Current;
}

static async Task ExpectProtocolAsync(byte[] bytes, string code)
{
    using var stream = new MemoryStream(bytes);
    try
    {
        _ = await ProviderFrameCodec.ReadAsync(stream);
        throw new InvalidOperationException("Expected protocol failure.");
    }
    catch (ProviderProtocolException ex)
    {
        Equal(code, ex.ErrorCode);
    }
}

static void ExpectProtocol(Action action, string code)
{
    try
    {
        action();
        throw new InvalidOperationException("Expected protocol failure.");
    }
    catch (ProviderProtocolException ex)
    {
        Equal(code, ex.ErrorCode);
    }
}

static byte[] Frame(
    string json,
    uint magic = ProviderProtocolConstants.FrameMagic,
    ushort version = ProviderProtocolConstants.FrameVersion,
    ushort flags = 0)
{
    var payload = Encoding.UTF8.GetBytes(json);
    return Header(payload.Length, magic, version, flags)
        .Concat(payload)
        .ToArray();
}

static byte[] Header(
    int length,
    uint magic = ProviderProtocolConstants.FrameMagic,
    ushort version = ProviderProtocolConstants.FrameVersion,
    ushort flags = 0)
{
    var header = new byte[ProviderProtocolConstants.HeaderLength];
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), magic);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), version);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), flags);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), length);
    return header;
}

static string EnvelopeJson(string suffix = "") =>
    "{\"schemaVersion\":\"1.0\",\"kind\":\"request\","
    + "\"requestId\":\"request\",\"generation\":1,"
    + "\"operation\":\"ping\",\"payload\":{}"
    + suffix + "}";

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Expected '{expected}', received '{actual}'.");
    }
}
