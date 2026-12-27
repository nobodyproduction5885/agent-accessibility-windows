using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentAccess.Core;

namespace AgentAccess.Provider.Protocol;

// This private child protocol reuses framing, not the supervisor's authority.
public static class ActionWorkerProtocol
{
    public const string Version = "action-worker/1.0";
    public const int MaximumFrameBytes = 128 * 1024;
    public static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ExecuteTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);

    public static string NewNonce() => Convert.ToHexString(
        RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static bool TokenEquals(string? left, string? right) =>
        left is not null && right is not null && left.Length == right.Length
        && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));

    public static string Digest(ActionWorkerRequest request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            request with { Digest = string.Empty }, ProviderJson.CreateOptions())))
            .ToLowerInvariant();

    public static void Validate(ActionWorkerRequest request)
    {
        Require(request.ProtocolVersion == Version
            && request.Action is not null && request.Binding is not null
            && request.Witness is not null, "ACTION_WORKER_REQUEST_INVALID");
        var action = request.Action;
        Require(action.SchemaVersion == AgentAccessVersion.UiActionRequestSchema
            && Enum.IsDefined(action.Action) && action.Action != UiActionKind.Focus
            // Matches the unchanged DefaultUiActionPolicy confirmation rule.
            // ActionWorkerContractTests checks every action against that policy;
            // reversible navigation remains distinct from confirmed mutation.
            && (action.Confirmed || action.Action is UiActionKind.Select
                or UiActionKind.Expand or UiActionKind.Collapse
                or UiActionKind.ScrollForward or UiActionKind.ScrollBackward)
            && action.Value is not { Length: > 4096 }
            && request.Binding.HasStableMutationIdentity,
            "ACTION_WORKER_BINDING_INVALID");
        ProviderProtocolValidator.ValidateRequestId(action.SnapshotId);
        ProviderProtocolValidator.ValidateRequestId(action.ElementId);
        Require(request.RegistryToken is { Length: >= 32 and <= 128 }
            && request.RegistryToken.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            && request.Witness.ForegroundWindow > 0
            && IsDigest(request.Digest) && TokenEquals(request.Digest, Digest(request)),
            "ACTION_WORKER_DIGEST_INVALID");
    }

    public static void ValidateEnvelope(
        ProviderEnvelope envelope, ProviderMessageKind kind, long generation,
        string nonce, string? requestId = null)
    {
        ProviderProtocolValidator.ValidateEnvelope(envelope, MaximumFrameBytes);
        Require(envelope.Kind == kind && envelope.Generation == generation
            && TokenEquals(envelope.Nonce, nonce)
            && (requestId is null || envelope.RequestId == requestId)
            && envelope.ErrorCode is null && envelope.ErrorMessage is null
            && envelope.Operation == (kind is ProviderMessageKind.Hello or ProviderMessageKind.Ready
                ? ProviderOperation.None : ProviderOperation.ExecuteAction),
            "ACTION_WORKER_CORRELATION_INVALID");
    }

    public static void ValidateResult(ActionWorkerResult result, ActionWorkerRequest request)
    {
        var action = request.Action;
        Require(result.ProtocolVersion == Version && result.Result is not null
            && result.RegistryConsumed && TokenEquals(result.Digest, request.Digest)
            && result.Result.SnapshotId == action.SnapshotId
            && result.Result.ElementId == action.ElementId
            && result.Result.Action == action.Action
            && double.IsFinite(result.DurationMs) && result.DurationMs is >= 0 and <= 30_000
            && result.Result.Message is { Length: <= 512 }
            && (result.Result.Succeeded ? result.Result.ErrorCode is null
                : result.Result.ErrorCode is not null
                    && ProviderProtocolValidator.IsBoundedCode(result.Result.ErrorCode)),
            "ACTION_WORKER_RESULT_INVALID");
        var redacted = UiActionResultSafety.Redact(result.Result);
        Require(redacted.ErrorCode == result.Result.ErrorCode
            && redacted.Message == result.Result.Message, "ACTION_WORKER_RESULT_REDACTION_INVALID");
    }

    public static bool IsDigest(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    public static void Require([DoesNotReturnIf(false)] bool condition, string code)
    {
        if (!condition)
        {
            throw new ProviderProtocolException(code,
                "The private action worker contract was rejected.");
        }
    }
}

public sealed record ActionWorkerHello(
    string ProtocolVersion, string ProductVersion,
    int WorkerProcessId, long WorkerStartTicks,
    int ParentProcessId, long ParentStartTicks);

public sealed record ActionWorkerReady(
    string ProtocolVersion, int ParentProcessId, long ParentStartTicks,
    int WorkerProcessId, long WorkerStartTicks);

public sealed record ActionWorkerWitness(long ForegroundWindow, int PointerX, int PointerY);

public sealed record ActionWorkerRequest(
    [property: JsonRequired] string ProtocolVersion,
    [property: JsonRequired] UiActionRequest Action,
    [property: JsonRequired] UiNativeActionBinding Binding,
    [property: JsonRequired] string RegistryToken,
    [property: JsonRequired] ActionWorkerWitness Witness,
    [property: JsonRequired] string Digest);

public sealed record ActionWorkerResult(
    string ProtocolVersion, string Digest, UiActionResult Result,
    bool RegistryConsumed, double DurationMs);
