using System.Text.Json;
using System.Text.Json.Serialization;
using AgentAccess.Core;

namespace AgentAccess.Provider.Protocol;

public static class ProviderProtocolConstants
{
    public const string SchemaVersion = "1.0";
    public const uint FrameMagic = 0x34504141;
    public const ushort FrameVersion = 1;
    public const int HeaderLength = 12;
    public const int DefaultMaxFrameBytes = 4 * 1024 * 1024;
    public const int MaximumFrameBytes = 16 * 1024 * 1024;
    public const int MaximumRequestIdLength = 64;
    public const int MaximumNonceLength = 128;
    public const int MaximumRegistryTokenLength = 128;
    public const int MaximumErrorLength = 512;
    public const int MaximumObservationSessions = 64;
    public const int MaximumObservationSessionHistory = 100_000;
    public const long MaximumDroppedObservationSignals = 1_000_000;
    public const int DefaultCaptureMaxDepth = 12;
    public const int MinimumCaptureMaxDepth = 1;
    public const int MaximumCaptureMaxDepth = 40;
    public const int DefaultCaptureMaxElements = 1200;
    public const int MinimumCaptureMaxElements = 10;
    public const int MaximumCaptureMaxElements = 10_000;
    public const int DefaultCaptureMaxValueLength = 4000;
    public const int MinimumCaptureMaxValueLength = 0;
    public const int MaximumCaptureMaxValueLength = 20_000;
}

public enum ProviderMessageKind
{
    Hello,
    Ready,
    Request,
    Response,
    Event,
    Heartbeat,
    Shutdown,
    Error
}

public enum ProviderOperation
{
    None,
    Ping,
    ListWindows,
    CaptureActiveWindow,
    CaptureWindow,
    CaptureObservationWindow,
    ExecuteAction,
    StartObservation,
    StopObservation,
    IsWindowAlive,
    Shutdown
}

public sealed record ProviderEnvelope(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] ProviderMessageKind Kind,
    [property: JsonRequired] string RequestId,
    [property: JsonRequired] long Generation,
    [property: JsonRequired] ProviderOperation Operation,
    JsonElement? Payload = null,
    string? Nonce = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    DateTimeOffset? SentAtUtc = null)
{
    public static ProviderEnvelope Create<TPayload>(
        ProviderMessageKind kind,
        string requestId,
        long generation,
        ProviderOperation operation,
        TPayload payload,
        string? nonce = null) =>
        new(
            ProviderProtocolConstants.SchemaVersion,
            kind,
            requestId,
            generation,
            operation,
            ProviderJson.ToElement(payload),
            nonce,
            SentAtUtc: DateTimeOffset.UtcNow);

    public static ProviderEnvelope Error(
        string requestId,
        long generation,
        ProviderOperation operation,
        string errorCode,
        string errorMessage) =>
        new(
            ProviderProtocolConstants.SchemaVersion,
            ProviderMessageKind.Error,
            requestId,
            generation,
            operation,
            ErrorCode: errorCode,
            ErrorMessage: ProviderProtocolValidator.BoundText(
                errorMessage,
                ProviderProtocolConstants.MaximumErrorLength),
            SentAtUtc: DateTimeOffset.UtcNow);
}

public sealed record ProviderHello(
    [property: JsonRequired] string Nonce,
    [property: JsonRequired] int WorkerProcessId,
    [property: JsonRequired] int ParentProcessId,
    [property: JsonRequired] string ProductVersion,
    [property: JsonRequired] string ProtocolVersion);

public sealed record ProviderReady(
    [property: JsonRequired] string Nonce,
    [property: JsonRequired] int SupervisorProcessId,
    [property: JsonRequired] string ProductVersion,
    [property: JsonRequired] string ProtocolVersion);

public sealed record ProviderPingResponse(
    DateTimeOffset Utc,
    int WorkerProcessId,
    long Generation,
    int ActiveObservations,
    string SchemaVersion = ProviderProtocolConstants.SchemaVersion);

public sealed record ProviderListWindowsResponse(
    [property: JsonRequired] IReadOnlyList<UiWindowCandidate> Windows);

public sealed record ProviderCaptureRequest(
    [property: JsonRequired] long? NativeWindowHandle,
    [property: JsonRequired] bool PublishActionRegistry,
    [property: JsonRequired] int MaxDepth,
    [property: JsonRequired] int MaxElements,
    [property: JsonRequired] int MaxValueLength);

public sealed record ProviderCaptureDiagnostics(
    double DurationMs,
    int ElementCount,
    bool Truncated,
    string? FailureCode = null);

public sealed record ProviderCaptureResponse(
    [property: JsonRequired] UiSnapshot Snapshot,
    long Generation,
    string? RegistryToken,
    [property: JsonRequired] ProviderCaptureDiagnostics Diagnostics);

public sealed record ProviderExecuteActionRequest(
    [property: JsonRequired] UiActionRequest Action,
    long Generation,
    [property: JsonRequired] string RegistryToken);

public sealed record ProviderExecuteActionResponse(
    [property: JsonRequired] UiActionResult Result,
    bool RegistryInvalidated,
    long Generation);

public sealed record ProviderWindowAliveRequest(long NativeWindowHandle);

public sealed record ProviderWindowAliveResponse(
    long NativeWindowHandle,
    bool IsAlive);

public sealed record ProviderStartObservationRequest(
    [property: JsonRequired] string SessionId,
    long NativeWindowHandle);

public sealed record ProviderStopObservationRequest(
    [property: JsonRequired] string SessionId);

public sealed record ProviderObservationResponse(
    [property: JsonRequired] string SessionId,
    bool Accepted);

public sealed record ProviderObservationSignalEvent(
    [property: JsonRequired] string SessionId,
    [property: JsonRequired] UiObservationSignal Signal,
    long DroppedBefore = 0);

public sealed record ProviderShutdownResponse(bool Accepted);

public static class ProviderRequestId
{
    public static string New() => Guid.NewGuid().ToString("N");
}
