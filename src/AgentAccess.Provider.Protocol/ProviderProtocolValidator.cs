using System.Text.Json;

namespace AgentAccess.Provider.Protocol;

public static class ProviderProtocolValidator
{
    public static void ValidateEnvelope(
        ProviderEnvelope envelope,
        int maximumFrameBytes = ProviderProtocolConstants.DefaultMaxFrameBytes)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!string.Equals(
                envelope.SchemaVersion,
                ProviderProtocolConstants.SchemaVersion,
                StringComparison.Ordinal))
        {
            throw new ProviderProtocolException(
                "PROVIDER_SCHEMA_MISMATCH",
                $"Unsupported provider schema '{envelope.SchemaVersion}'.");
        }

        if (!Enum.IsDefined(envelope.Kind)
            || !Enum.IsDefined(envelope.Operation))
        {
            throw new ProviderProtocolException(
                "PROVIDER_ENUM_INVALID",
                "The provider message contains an undefined kind or operation.");
        }

        if (envelope.Generation <= 0)
        {
            throw new ProviderProtocolException(
                "PROVIDER_GENERATION_INVALID",
                "Provider generation must be positive.");
        }

        ValidateRequestId(envelope.RequestId);
        if (envelope.Nonce is { Length: > ProviderProtocolConstants.MaximumNonceLength })
        {
            throw new ProviderProtocolException(
                "PROVIDER_NONCE_TOO_LONG",
                "Provider nonce exceeds the bounded contract.");
        }

        if (envelope.ErrorCode is { } errorCode
            && !IsBoundedCode(errorCode))
        {
            throw new ProviderProtocolException(
                "PROVIDER_ERROR_CODE_INVALID",
                "Provider error code must be a bounded uppercase code.");
        }

        if (envelope.ErrorMessage is { Length: > ProviderProtocolConstants.MaximumErrorLength })
        {
            throw new ProviderProtocolException(
                "PROVIDER_ERROR_TOO_LONG",
                "Provider error text exceeds the bounded contract.");
        }

        if (maximumFrameBytes is < 1024
            or > ProviderProtocolConstants.MaximumFrameBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumFrameBytes));
        }

        switch (envelope.Kind)
        {
            case ProviderMessageKind.Hello or ProviderMessageKind.Ready:
                if (envelope.Operation != ProviderOperation.None
                    || string.IsNullOrWhiteSpace(envelope.Nonce))
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_HANDSHAKE_INVALID",
                        "Handshake messages require a nonce and no provider operation.");
                }
                break;
            case ProviderMessageKind.Request:
                if (envelope.Operation is ProviderOperation.None)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_OPERATION_REQUIRED",
                        "Provider requests require an operation.");
                }
                break;
            case ProviderMessageKind.Response:
                if (envelope.Operation is ProviderOperation.None)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_OPERATION_REQUIRED",
                        "Provider responses require an operation.");
                }
                break;
            case ProviderMessageKind.Event:
                if (envelope.Operation != ProviderOperation.StartObservation)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_EVENT_INVALID",
                        "Only observation messages may be emitted as provider events.");
                }
                break;
            case ProviderMessageKind.Heartbeat:
                if (envelope.Operation != ProviderOperation.Ping)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_HEARTBEAT_INVALID",
                        "Heartbeat messages must use the ping operation.");
                }
                break;
            case ProviderMessageKind.Error:
                if (string.IsNullOrWhiteSpace(envelope.ErrorCode))
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_ERROR_INVALID",
                        "Provider error messages require an error code.");
                }
                break;
            case ProviderMessageKind.Shutdown:
                if (envelope.Operation != ProviderOperation.Shutdown)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_SHUTDOWN_INVALID",
                        "Shutdown messages must use the shutdown operation.");
                }
                break;
        }

        if (envelope.Payload is JsonElement payload
            && payload.ValueKind is JsonValueKind.String
            && payload.GetString() is { Length: > ProviderProtocolConstants.DefaultMaxFrameBytes })
        {
            throw new ProviderProtocolException(
                "PROVIDER_PAYLOAD_TOO_LARGE",
                "Provider payload exceeds the bounded contract.");
        }
    }

    public static void ValidateRequestId(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)
            || requestId.Length > ProviderProtocolConstants.MaximumRequestIdLength
            || requestId.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not '-' and not '_' and not '.' and not ':'))
        {
            throw new ProviderProtocolException(
                "PROVIDER_REQUEST_ID_INVALID",
                "Provider request IDs must be 1-64 bounded ASCII identifier characters.");
        }
    }

    public static void ValidateCaptureMode(
        ProviderOperation operation,
        bool publishActionRegistry)
    {
        var valid = operation switch
        {
            ProviderOperation.CaptureActiveWindow
                or ProviderOperation.CaptureWindow =>
                    publishActionRegistry,
            ProviderOperation.CaptureObservationWindow =>
                !publishActionRegistry,
            _ => false
        };
        if (!valid)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_MODE_INVALID",
                "Provider capture registry publication must match the requested capture operation.");
        }
    }

    public static string BoundText(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = new string(value
            .Where(character => !char.IsControl(character))
            .Take(maximum)
            .ToArray());
        return normalized;
    }

    public static bool IsBoundedCode(string value) =>
        value is not null
        &&
        value.Length is >= 1 and <= 96
        && value.All(character =>
            char.IsAsciiLetterUpper(character)
            || char.IsAsciiDigit(character)
            || character == '_');
}
