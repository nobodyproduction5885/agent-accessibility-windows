using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using AgentAccess.External.Protocol;

var tests = new (string Name, Func<Task> Run)[]
{
    ("request round trip", RequestRoundTripAsync),
    ("hello validation", HelloValidationAsync),
    ("ready validation", ReadyValidationAsync),
    ("ready response bound", ReadyResponseBoundAsync),
    ("gateway response validation", GatewayResponseValidationAsync),
    ("correlated request error", CorrelatedRequestErrorAsync),
    ("pre-authentication error", PreAuthenticationErrorAsync),
    ("uncorrelated request error rejected", UncorrelatedRequestErrorAsync),
    ("clean EOF", CleanEofAsync),
    ("bad magic", () => HeaderFailureAsync(
        mutate: header => header[0] ^= 0xff,
        "EXTERNAL_FRAME_MAGIC_INVALID")),
    ("bad wire version", () => HeaderFailureAsync(
        mutate: header => BinaryPrimitives.WriteUInt16LittleEndian(
            header.AsSpan(4, 2), 99),
        "EXTERNAL_PROTOCOL_MISMATCH")),
    ("unknown flags", () => HeaderFailureAsync(
        mutate: header => BinaryPrimitives.WriteUInt16LittleEndian(
            header.AsSpan(6, 2), 1),
        "EXTERNAL_FRAME_FLAGS_INVALID")),
    ("zero length", () => HeaderFailureAsync(
        mutate: header => BinaryPrimitives.WriteInt32LittleEndian(
            header.AsSpan(8, 4), 0),
        "EXTERNAL_FRAME_TOO_LARGE")),
    ("oversized length", () => HeaderFailureAsync(
        mutate: header => BinaryPrimitives.WriteInt32LittleEndian(
            header.AsSpan(8, 4),
            ExternalProtocolConstants.DefaultMaximumFrameBytes + 1),
        "EXTERNAL_FRAME_TOO_LARGE")),
    ("truncated header", TruncatedHeaderAsync),
    ("truncated body", TruncatedBodyAsync),
    ("invalid UTF8 JSON", InvalidJsonAsync),
    ("unknown envelope member", UnknownMemberAsync),
    ("duplicate envelope member", DuplicateMemberAsync),
    ("numeric enum rejected", NumericEnumAsync),
    ("invalid schema rejected", InvalidSchemaAsync),
    ("invalid request id rejected", InvalidRequestIdAsync),
    ("request requires operation", MissingOperationAsync),
    ("request requires session", MissingSessionAsync),
    ("hello cannot carry session", HelloSessionAsync),
    ("idempotency only for action execute", WrongIdempotencyOperationAsync),
    ("bounded error code", InvalidErrorCodeAsync),
    ("bounded error message", InvalidErrorMessageAsync),
    ("undefined enum rejected", UndefinedEnumAsync),
    ("payload deserialization strict", StrictPayloadAsync),
    ("frame write enforces maximum", FrameWriteMaximumAsync)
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

Console.WriteLine(
    $"External protocol self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
if (failures.Count != 0)
{
    Environment.ExitCode = 1;
}

static ExternalEnvelope RequestEnvelope() =>
    ExternalEnvelope.Create(
        ExternalMessageKind.Request,
        "req_0123456789abcdef",
        ExternalOperation.WindowsList,
        new { },
        "session_0123456789abcdef");

static async Task RequestRoundTripAsync()
{
    await using var stream = new MemoryStream();
    var expected = RequestEnvelope();
    await ExternalFrameCodec.WriteAsync(stream, expected);
    stream.Position = 0;
    var actual = await ExternalFrameCodec.ReadAsync(stream)
        ?? throw new InvalidOperationException("Expected frame.");
    Equal(expected.Kind, actual.Kind);
    Equal(expected.RequestId, actual.RequestId);
    Equal(expected.SessionId, actual.SessionId);
    Equal(expected.Operation, actual.Operation);
}

static Task HelloValidationAsync()
{
    ExternalProtocolValidator.ValidateHello(new ExternalHello(
        "client_0123456789abcdef",
        new string('s', 48),
        "nonce_0123456789abcdef",
        "AgentAccess.Test",
        "1.0"));
    ExpectCode(
        () => ExternalProtocolValidator.ValidateHello(new ExternalHello(
            "client bad",
            "secret",
            "nonce",
            "product",
            "1")),
        "EXTERNAL_HELLO_INVALID");
    return Task.CompletedTask;
}

static ExternalReady Ready(
    DateTimeOffset? expiresAtUtc = null,
    int maximumResponseBytes = 16 * 1024) =>
    new(
        "session_0123456789abcdef",
        "client_0123456789abcdef",
        "binding_0123456789abcdef",
        AuthorizationRevision: 7,
        "0.6.0-dev",
        ExternalProtocolConstants.SchemaVersion,
        MaximumFrameBytes: 64 * 1024,
        MaximumResponseBytes: maximumResponseBytes,
        RequestTimeoutMs: 5000,
        ActionsAvailable: false,
        expiresAtUtc ?? DateTimeOffset.UtcNow.AddMinutes(1),
        "nonce_0123456789abcdef");

static Task ReadyValidationAsync()
{
    ExternalProtocolValidator.ValidateReady(Ready());
    ExpectCode(
        () => ExternalProtocolValidator.ValidateReady(Ready(
            DateTimeOffset.UtcNow.AddSeconds(-1))),
        "EXTERNAL_READY_INVALID");
    return Task.CompletedTask;
}

static Task ReadyResponseBoundAsync()
{
    ExpectCode(
        () => ExternalProtocolValidator.ValidateReady(Ready(
            maximumResponseBytes: 40 * 1024)),
        "EXTERNAL_READY_INVALID");
    return Task.CompletedTask;
}

static Task GatewayResponseValidationAsync()
{
    ExternalProtocolValidator.ValidateGatewayResponse(
        new ExternalGatewayResponse(
            200,
            "application/json",
            JsonSerializer.SerializeToElement(new { ok = true })));
    ExpectCode(
        () => ExternalProtocolValidator.ValidateGatewayResponse(
            new ExternalGatewayResponse(
                999,
                "application/json",
                JsonSerializer.SerializeToElement(new { }))),
        "EXTERNAL_RESPONSE_INVALID");
    return Task.CompletedTask;
}

static Task CorrelatedRequestErrorAsync()
{
    ExternalProtocolValidator.ValidateEnvelope(
        ExternalEnvelope.Create(
            ExternalMessageKind.Error,
            "req_0123456789abcdef",
            ExternalOperation.WindowsList,
            new { },
            "session_0123456789abcdef",
            errorCode: "EXTERNAL_REQUEST_INVALID",
            errorMessage: "The request was rejected."));
    return Task.CompletedTask;
}

static Task PreAuthenticationErrorAsync()
{
    ExternalProtocolValidator.ValidateEnvelope(
        ExternalEnvelope.Create(
            ExternalMessageKind.Error,
            "req_hello",
            ExternalOperation.None,
            new { },
            errorCode: "EXTERNAL_ADMISSION_REJECTED",
            errorMessage: "The connection was rejected."));
    return Task.CompletedTask;
}

static Task UncorrelatedRequestErrorAsync() =>
    ExpectEnvelopeCodeAsync(
        ExternalEnvelope.Create(
            ExternalMessageKind.Error,
            "req_error",
            ExternalOperation.WindowsList,
            new { },
            errorCode: "EXTERNAL_FAILURE",
            errorMessage: "failed"),
        "EXTERNAL_ERROR_INVALID");

static async Task CleanEofAsync()
{
    await using var stream = new MemoryStream();
    var envelope = await ExternalFrameCodec.ReadAsync(stream);
    True(envelope is null);
}

static async Task HeaderFailureAsync(
    Action<byte[]> mutate,
    string expectedCode)
{
    var bytes = await FrameBytesAsync(RequestEnvelope());
    mutate(bytes);
    await ExpectCodeAsync(
        () => ExternalFrameCodec.ReadAsync(
            new MemoryStream(bytes)).AsTask(),
        expectedCode);
}

static async Task TruncatedHeaderAsync()
{
    var bytes = await FrameBytesAsync(RequestEnvelope());
    await ExpectCodeAsync(
        () => ExternalFrameCodec.ReadAsync(
            new MemoryStream(bytes[..5])).AsTask(),
        "EXTERNAL_FRAME_TRUNCATED");
}

static async Task TruncatedBodyAsync()
{
    var bytes = await FrameBytesAsync(RequestEnvelope());
    await ExpectCodeAsync(
        () => ExternalFrameCodec.ReadAsync(
            new MemoryStream(bytes[..^1])).AsTask(),
        "EXTERNAL_FRAME_TRUNCATED");
}

static Task InvalidJsonAsync() =>
    RawJsonFailureAsync("{not-json", "EXTERNAL_MESSAGE_INVALID");

static Task UnknownMemberAsync()
{
    var json = ValidEnvelopeJson();
    return RawJsonFailureAsync(
        json[..^1] + ",\"unknown\":true}",
        "EXTERNAL_MESSAGE_INVALID");
}

static Task DuplicateMemberAsync() =>
    RawJsonFailureAsync(
        ValidEnvelopeJson().Replace(
            "\"schemaVersion\":\"1.0\"",
            "\"schemaVersion\":\"1.0\",\"schemaVersion\":\"1.0\"",
            StringComparison.Ordinal),
        "EXTERNAL_MESSAGE_INVALID");

static Task NumericEnumAsync() =>
    RawJsonFailureAsync(
        ValidEnvelopeJson().Replace(
            "\"kind\":\"request\"",
            "\"kind\":2",
            StringComparison.Ordinal),
        "EXTERNAL_MESSAGE_INVALID");

static Task InvalidSchemaAsync() =>
    ExpectEnvelopeCodeAsync(
        RequestEnvelope() with { SchemaVersion = "99" },
        "EXTERNAL_PROTOCOL_MISMATCH");

static Task InvalidRequestIdAsync() =>
    ExpectEnvelopeCodeAsync(
        RequestEnvelope() with { RequestId = "bad id" },
        "EXTERNAL_REQUEST_ID_INVALID");

static Task MissingOperationAsync() =>
    ExpectEnvelopeCodeAsync(
        RequestEnvelope() with { Operation = ExternalOperation.None },
        "EXTERNAL_REQUEST_INVALID");

static Task MissingSessionAsync() =>
    ExpectEnvelopeCodeAsync(
        RequestEnvelope() with { SessionId = null },
        "EXTERNAL_REQUEST_INVALID");

static Task HelloSessionAsync() =>
    ExpectEnvelopeCodeAsync(
        ExternalEnvelope.Create(
            ExternalMessageKind.Hello,
            "req_hello",
            ExternalOperation.None,
            new { },
            "session_bad"),
        "EXTERNAL_HELLO_INVALID");

static Task WrongIdempotencyOperationAsync() =>
    ExpectEnvelopeCodeAsync(
        RequestEnvelope() with { IdempotencyKey = "idem_1" },
        "EXTERNAL_IDEMPOTENCY_INVALID");

static Task InvalidErrorCodeAsync() =>
    ExpectEnvelopeCodeAsync(
        ExternalEnvelope.Create(
            ExternalMessageKind.Error,
            "req_error",
            ExternalOperation.None,
            new { },
            errorCode: "bad-code",
            errorMessage: "failed"),
        "EXTERNAL_ERROR_CODE_INVALID");

static Task InvalidErrorMessageAsync() =>
    ExpectEnvelopeCodeAsync(
        ExternalEnvelope.Create(
            ExternalMessageKind.Error,
            "req_error",
            ExternalOperation.None,
            new { },
            errorCode: "EXTERNAL_FAILURE",
            errorMessage: new string('x', 513)),
        "EXTERNAL_ERROR_MESSAGE_INVALID");

static Task UndefinedEnumAsync() =>
    ExpectEnvelopeCodeAsync(
        RequestEnvelope() with
        {
            Operation = (ExternalOperation)999
        },
        "EXTERNAL_ENUM_INVALID");

static Task StrictPayloadAsync()
{
    var envelope = ExternalEnvelope.Create(
        ExternalMessageKind.Hello,
        "req_hello",
        ExternalOperation.None,
        new
        {
            clientId = "client_1",
            clientSecret = "secret",
            nonce = "nonce_1",
            productName = "test",
            productVersion = "1",
            unknown = true
        });
    ExpectCode(
        () => ExternalJson.ReadPayload<ExternalHello>(envelope),
        "EXTERNAL_PAYLOAD_INVALID");
    return Task.CompletedTask;
}

static async Task FrameWriteMaximumAsync()
{
    var envelope = ExternalEnvelope.Create(
        ExternalMessageKind.Request,
        "req_large",
        ExternalOperation.ActionPreview,
        new { value = new string('x', 2048) },
        "session_1");
    await ExpectCodeAsync(
        () => ExternalFrameCodec.WriteAsync(
            new MemoryStream(),
            envelope,
            maximumFrameBytes: 1024).AsTask(),
        "EXTERNAL_FRAME_TOO_LARGE");
}

static Task ExpectEnvelopeCodeAsync(
    ExternalEnvelope envelope,
    string expectedCode)
{
    ExpectCode(
        () => ExternalProtocolValidator.ValidateEnvelope(envelope),
        expectedCode);
    return Task.CompletedTask;
}

static async Task RawJsonFailureAsync(
    string json,
    string expectedCode)
{
    var payload = Encoding.UTF8.GetBytes(json);
    var header = new byte[ExternalProtocolConstants.HeaderBytes];
    BinaryPrimitives.WriteUInt32LittleEndian(
        header.AsSpan(0, 4),
        ExternalProtocolConstants.FrameMagic);
    BinaryPrimitives.WriteUInt16LittleEndian(
        header.AsSpan(4, 2),
        ExternalProtocolConstants.WireVersion);
    BinaryPrimitives.WriteInt32LittleEndian(
        header.AsSpan(8, 4),
        payload.Length);
    await using var stream = new MemoryStream();
    await stream.WriteAsync(header);
    await stream.WriteAsync(payload);
    stream.Position = 0;
    await ExpectCodeAsync(
        () => ExternalFrameCodec.ReadAsync(stream).AsTask(),
        expectedCode);
}

static string ValidEnvelopeJson() =>
    JsonSerializer.Serialize(RequestEnvelope(), ExternalJson.Options);

static async Task<byte[]> FrameBytesAsync(ExternalEnvelope envelope)
{
    await using var stream = new MemoryStream();
    await ExternalFrameCodec.WriteAsync(stream, envelope);
    return stream.ToArray();
}

static void ExpectCode(Action action, string expectedCode)
{
    try
    {
        action();
        throw new InvalidOperationException(
            $"Expected error '{expectedCode}'.");
    }
    catch (ExternalProtocolException ex)
    {
        Equal(expectedCode, ex.ErrorCode);
    }
}

static async Task ExpectCodeAsync(
    Func<Task> action,
    string expectedCode)
{
    try
    {
        await action();
        throw new InvalidOperationException(
            $"Expected error '{expectedCode}'.");
    }
    catch (ExternalProtocolException ex)
    {
        Equal(expectedCode, ex.ErrorCode);
    }
}

static void True(bool value)
{
    if (!value)
    {
        throw new InvalidOperationException("Expected true.");
    }
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Expected '{expected}', received '{actual}'.");
    }
}
