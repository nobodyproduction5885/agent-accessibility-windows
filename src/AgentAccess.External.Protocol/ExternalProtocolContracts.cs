using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentAccess.External.Protocol;

public static class ExternalProtocolConstants
{
    public const string SchemaVersion = "1.0";
    public const uint FrameMagic = 0x58434141;
    public const ushort WireVersion = 1;
    public const int HeaderBytes = 12;
    public const int DefaultMaximumFrameBytes = 1024 * 1024;
    public const int MaximumFrameBytes = 4 * 1024 * 1024;
    public const int DefaultMaximumResponseBytes = 256 * 1024;
    public const int MaximumResponseBytes = 2 * 1024 * 1024;
    public const int MaximumRequestIdLength = 64;
    public const int MaximumSessionIdLength = 80;
    public const int MaximumClientIdLength = 80;
    public const int MaximumSecretLength = 512;
    public const int MaximumNonceLength = 128;
    public const int MaximumProductNameLength = 120;
    public const int MaximumProductVersionLength = 64;
    public const int MaximumErrorCodeLength = 96;
    public const int MaximumErrorMessageLength = 512;
    public const int MaximumIdempotencyKeyLength = 200;
}

public enum ExternalMessageKind
{
    Hello,
    Ready,
    Request,
    Response,
    Error,
    Goodbye
}

public enum ExternalOperation
{
    None,
    ServiceInfo,
    GatewayHealth,
    ProviderHealth,
    WindowsList,
    SnapshotCaptureHandle,
    SnapshotCaptureMatch,
    SnapshotsList,
    SnapshotLatest,
    SnapshotGet,
    SnapshotTree,
    SnapshotElement,
    ElementSearch,
    ObservationStart,
    ObservationStatus,
    ObservationEvents,
    ObservationRefresh,
    ObservationStop,
    ActionPreview,
    ActionExecute,
    ApprovalGet
}

public sealed record ExternalEnvelope(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] ExternalMessageKind Kind,
    [property: JsonRequired] string RequestId,
    string? SessionId,
    [property: JsonRequired] ExternalOperation Operation,
    [property: JsonRequired] JsonElement Payload,
    string? IdempotencyKey = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    DateTimeOffset? SentAtUtc = null)
{
    public static ExternalEnvelope Create<T>(
        ExternalMessageKind kind,
        string requestId,
        ExternalOperation operation,
        T payload,
        string? sessionId = null,
        string? idempotencyKey = null,
        string? errorCode = null,
        string? errorMessage = null) =>
        new(
            ExternalProtocolConstants.SchemaVersion,
            kind,
            requestId,
            sessionId,
            operation,
            JsonSerializer.SerializeToElement(
                payload,
                ExternalJson.Options),
            idempotencyKey,
            errorCode,
            errorMessage,
            DateTimeOffset.UtcNow);
}

public sealed record ExternalHello(
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string ClientSecret,
    [property: JsonRequired] string Nonce,
    [property: JsonRequired] string ProductName,
    [property: JsonRequired] string ProductVersion);

public sealed record ExternalReady(
    [property: JsonRequired] string SessionId,
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string BindingId,
    [property: JsonRequired] long AuthorizationRevision,
    [property: JsonRequired] string GatewayVersion,
    [property: JsonRequired] string ProtocolVersion,
    [property: JsonRequired] int MaximumFrameBytes,
    [property: JsonRequired] int MaximumResponseBytes,
    [property: JsonRequired] int RequestTimeoutMs,
    [property: JsonRequired] bool ActionsAvailable,
    [property: JsonRequired] DateTimeOffset ExpiresAtUtc,
    [property: JsonRequired] string Nonce);

public sealed record ExternalGatewayResponse(
    [property: JsonRequired] int StatusCode,
    [property: JsonRequired] string ContentType,
    [property: JsonRequired] JsonElement Body);

public sealed record ExternalServiceInfo(
    [property: JsonRequired] string Service,
    [property: JsonRequired] string Version,
    [property: JsonRequired] string ProtocolVersion,
    [property: JsonRequired] bool ActionsEnabled,
    [property: JsonRequired] bool NamedPipeIdentityImplemented);

public sealed record ExternalGatewayHealthSnapshot(
    [property: JsonRequired] string State,
    [property: JsonRequired] string ProtocolVersion,
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] long AuthorizationRevision,
    [property: JsonRequired] int ActiveConnections,
    [property: JsonRequired] long AcceptedConnections,
    [property: JsonRequired] long RejectedConnections,
    [property: JsonRequired] long Requests,
    [property: JsonRequired] long Timeouts,
    string? LastFailureCode,
    DateTimeOffset? LastFailureAtUtc,
    [property: JsonRequired] int MaximumConnections,
    [property: JsonRequired] int MaximumFrameBytes,
    [property: JsonRequired] int MaximumResponseBytes,
    [property: JsonRequired] int RequestTimeoutMs,
    [property: JsonRequired] int IdleTimeoutSeconds,
    [property: JsonRequired] int ConnectionLifetimeSeconds);

public static class ExternalRequestId
{
    public static string New() =>
        $"req_{Guid.NewGuid():N}";

    public static string NewSession() =>
        $"session_{Guid.NewGuid():N}";
}
