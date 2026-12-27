namespace AgentAccess.External.Protocol;

public static class ExternalProtocolValidator
{
    public static void ValidateEnvelope(ExternalEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!string.Equals(
                envelope.SchemaVersion,
                ExternalProtocolConstants.SchemaVersion,
                StringComparison.Ordinal))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_PROTOCOL_MISMATCH",
                "The external protocol version is unsupported.");
        }

        if (!Enum.IsDefined(envelope.Kind)
            || !Enum.IsDefined(envelope.Operation))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_ENUM_INVALID",
                "The external message contains an undefined enum value.");
        }

        ValidateRequestId(envelope.RequestId);
        if (envelope.SessionId is { } sessionId)
        {
            ValidateSessionId(sessionId);
        }

        if (envelope.Payload.ValueKind
            is System.Text.Json.JsonValueKind.Undefined)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_PAYLOAD_INVALID",
                "The external message payload is required.");
        }

        if (envelope.IdempotencyKey is { } idempotencyKey
            && (envelope.Operation != ExternalOperation.ActionExecute
                || idempotencyKey.Length is < 1
                    or > ExternalProtocolConstants
                        .MaximumIdempotencyKeyLength
                || idempotencyKey.Any(char.IsControl)))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_IDEMPOTENCY_INVALID",
                "The idempotency key is invalid for this operation.");
        }

        if (envelope.ErrorCode is { } errorCode
            && !IsBoundedCode(errorCode))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_ERROR_CODE_INVALID",
                "The external error code is invalid.");
        }

        if (envelope.ErrorMessage is { } errorMessage
            && (errorMessage.Length
                    > ExternalProtocolConstants.MaximumErrorMessageLength
                || errorMessage.Any(char.IsControl)))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_ERROR_MESSAGE_INVALID",
                "The external error message exceeds its bounded contract.");
        }

        switch (envelope.Kind)
        {
            case ExternalMessageKind.Hello:
                Require(
                    envelope.Operation == ExternalOperation.None
                    && envelope.SessionId is null
                    && envelope.IdempotencyKey is null
                    && envelope.ErrorCode is null,
                    "EXTERNAL_HELLO_INVALID");
                break;
            case ExternalMessageKind.Ready:
                Require(
                    envelope.Operation == ExternalOperation.None
                    && envelope.SessionId is not null
                    && envelope.IdempotencyKey is null
                    && envelope.ErrorCode is null,
                    "EXTERNAL_READY_INVALID");
                break;
            case ExternalMessageKind.Request:
                Require(
                    envelope.Operation != ExternalOperation.None
                    && envelope.SessionId is not null
                    && envelope.ErrorCode is null,
                    "EXTERNAL_REQUEST_INVALID");
                break;
            case ExternalMessageKind.Response:
                Require(
                    envelope.Operation != ExternalOperation.None
                    && envelope.SessionId is not null
                    && envelope.IdempotencyKey is null
                    && envelope.ErrorCode is null,
                    "EXTERNAL_RESPONSE_INVALID");
                break;
            case ExternalMessageKind.Error:
                Require(
                    envelope.ErrorCode is not null
                    && envelope.IdempotencyKey is null
                    && (envelope.Operation == ExternalOperation.None
                        ? envelope.SessionId is null
                        : envelope.SessionId is not null),
                    "EXTERNAL_ERROR_INVALID");
                break;
            case ExternalMessageKind.Goodbye:
                Require(
                    envelope.Operation == ExternalOperation.None
                    && envelope.SessionId is not null
                    && envelope.IdempotencyKey is null
                    && envelope.ErrorCode is null,
                    "EXTERNAL_GOODBYE_INVALID");
                break;
        }
    }

    public static void ValidateHello(ExternalHello hello)
    {
        ArgumentNullException.ThrowIfNull(hello);
        if (!IsIdentifier(
                hello.ClientId,
                ExternalProtocolConstants.MaximumClientIdLength)
            || string.IsNullOrWhiteSpace(hello.ClientSecret)
            || hello.ClientSecret.Length
                > ExternalProtocolConstants.MaximumSecretLength
            || hello.ClientSecret.Any(char.IsControl)
            || !IsIdentifier(
                hello.Nonce,
                ExternalProtocolConstants.MaximumNonceLength)
            || !IsBoundedText(
                hello.ProductName,
                ExternalProtocolConstants.MaximumProductNameLength)
            || !IsBoundedText(
                hello.ProductVersion,
                ExternalProtocolConstants.MaximumProductVersionLength))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_HELLO_INVALID",
                "The external client hello is invalid.");
        }
    }

    public static void ValidateReady(ExternalReady ready)
    {
        ArgumentNullException.ThrowIfNull(ready);
        ValidateSessionId(ready.SessionId);
        if (!IsIdentifier(
                ready.ClientId,
                ExternalProtocolConstants.MaximumClientIdLength)
            || !IsIdentifier(ready.BindingId, 80)
            || ready.AuthorizationRevision < 0
            || !string.Equals(
                ready.ProtocolVersion,
                ExternalProtocolConstants.SchemaVersion,
                StringComparison.Ordinal)
            || ready.MaximumFrameBytes is < 1024
                or > ExternalProtocolConstants.MaximumFrameBytes
            || ready.MaximumResponseBytes is < 1024
                or > ExternalProtocolConstants.MaximumResponseBytes
            || ready.MaximumResponseBytes > ready.MaximumFrameBytes / 2
            || ready.RequestTimeoutMs is < 100 or > 300_000
            || ready.ExpiresAtUtc <= DateTimeOffset.UtcNow
            || !IsIdentifier(
                ready.Nonce,
                ExternalProtocolConstants.MaximumNonceLength))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_READY_INVALID",
                "The external gateway ready response is invalid.");
        }
    }

    public static void ValidateGatewayResponse(
        ExternalGatewayResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.StatusCode is < 100 or > 599
            || !IsBoundedText(response.ContentType, 120)
            || response.Body.ValueKind
                is System.Text.Json.JsonValueKind.Undefined)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_RESPONSE_INVALID",
                "The external gateway response is invalid.");
        }
    }

    public static void ValidateRequestId(string value)
    {
        if (!IsIdentifier(
            value,
            ExternalProtocolConstants.MaximumRequestIdLength))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_REQUEST_ID_INVALID",
                "The external request ID is invalid.");
        }
    }

    public static void ValidateSessionId(string value)
    {
        if (!IsIdentifier(
            value,
            ExternalProtocolConstants.MaximumSessionIdLength))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_SESSION_ID_INVALID",
                "The external session ID is invalid.");
        }
    }

    public static bool IsBoundedCode(string? value) =>
        value is
        {
            Length: >= 1 and <=
            ExternalProtocolConstants.MaximumErrorCodeLength
        }
        && value.All(character =>
            char.IsAsciiLetterUpper(character)
            || char.IsAsciiDigit(character)
            || character == '_');

    public static bool IsIdentifier(string? value, int maximum) =>
        value is { Length: >= 1 }
        && value.Length <= maximum
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.' or ':');

    public static bool IsBoundedText(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximum
        && !value.Any(char.IsControl);

    private static void Require(bool condition, string errorCode)
    {
        if (!condition)
        {
            throw new ExternalProtocolException(
                errorCode,
                "The external message kind and fields are inconsistent.");
        }
    }
}
