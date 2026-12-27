using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.External.Protocol;

namespace AgentAccess.External.Server;

public sealed record ExternalGatewaySession(
    string SessionId,
    AgentAccessPrincipal Principal,
    string ClientSecret,
    string BindingId,
    long AuthorizationRevision,
    ExternalObservedWindowsIdentity Identity,
    DateTimeOffset ExpiresAtUtc)
{
    public string ClientId => Principal.ClientId;
}

public sealed class ExternalGatewayRouteMapper
{
    private readonly ExternalGatewayOptions _options;

    public ExternalGatewayRouteMapper(ExternalGatewayOptions options)
    {
        _options = options.Validate();
    }

    public async Task<ExternalGatewayResponse> ForwardAsync(
        ExternalEnvelope envelope,
        ExternalGatewaySession session,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);
        if (session.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_SESSION_EXPIRED",
                "The external session expired.");
        }

        if (envelope.Operation == ExternalOperation.ActionExecute
            && !_options.ActionsEnabled)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_ACTIONS_DISABLED",
                "Mutating actions are disabled on the external gateway.");
        }

        using var request = BuildRequest(envelope);
        request.Headers.TryAddWithoutValidation(
            "X-AgentAccess-Client-Id",
            session.ClientId);
        request.Headers.TryAddWithoutValidation(
            "X-AgentAccess-Client-Secret",
            session.ClientSecret);
        if (envelope.Operation == ExternalOperation.ActionExecute)
        {
            if (string.IsNullOrWhiteSpace(envelope.IdempotencyKey))
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_IDEMPOTENCY_REQUIRED",
                    "Mutating external actions require an idempotency key.");
            }

            request.Headers.TryAddWithoutValidation(
                "Idempotency-Key",
                envelope.IdempotencyKey);
        }

        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        var bytes = await ReadBoundedResponseAsync(
            response.Content,
            cancellationToken).ConfigureAwait(false);

        var mediaType = response.Content.Headers.ContentType?.MediaType
            ?? "application/json";
        JsonElement body;
        if (bytes.Length == 0
            && response.StatusCode == System.Net.HttpStatusCode.NoContent)
        {
            body = JsonSerializer.SerializeToElement<object?>(null);
            mediaType = "application/json";
        }
        else if (mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var document = JsonDocument.Parse(bytes);
                body = document.RootElement.Clone();
            }
            catch (JsonException ex)
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_UPSTREAM_RESPONSE_INVALID",
                    "The secure host returned invalid JSON.",
                    ex);
            }
        }
        else if (mediaType.StartsWith(
            "text/plain",
            StringComparison.OrdinalIgnoreCase))
        {
            var text = Encoding.UTF8.GetString(bytes);
            body = JsonSerializer.SerializeToElement(
                new { text },
                ExternalJson.Options);
            mediaType = "application/json";
        }
        else
        {
            throw new ExternalProtocolException(
                "EXTERNAL_UPSTREAM_CONTENT_TYPE_INVALID",
                "The secure host returned an unsupported content type.");
        }

        return new ExternalGatewayResponse(
            (int)response.StatusCode,
            mediaType,
            body);
    }

    private HttpRequestMessage BuildRequest(ExternalEnvelope envelope)
    {
        ExternalProtocolValidator.ValidateEnvelope(envelope);
        return envelope.Operation switch
        {
            ExternalOperation.ServiceInfo => Empty(
                HttpMethod.Get,
                "/"),
            ExternalOperation.GatewayHealth => Empty(
                HttpMethod.Get,
                "/v1/external/health"),
            ExternalOperation.ProviderHealth => Empty(
                HttpMethod.Get,
                "/v1/provider/health"),
            ExternalOperation.WindowsList => Empty(
                HttpMethod.Get,
                "/v1/windows"),
            ExternalOperation.SnapshotCaptureHandle =>
                CaptureHandle(envelope.Payload),
            ExternalOperation.SnapshotCaptureMatch =>
                CaptureMatch(envelope.Payload),
            ExternalOperation.SnapshotsList =>
                SnapshotsList(envelope.Payload),
            ExternalOperation.SnapshotLatest => Empty(
                HttpMethod.Get,
                "/v1/snapshots/latest"),
            ExternalOperation.SnapshotGet => SnapshotGet(
                envelope.Payload,
                suffix: string.Empty),
            ExternalOperation.SnapshotTree => SnapshotGet(
                envelope.Payload,
                suffix: "/tree"),
            ExternalOperation.SnapshotElement =>
                SnapshotElement(envelope.Payload),
            ExternalOperation.ElementSearch =>
                ElementSearch(envelope.Payload),
            ExternalOperation.ObservationStart => JsonBody(
                HttpMethod.Post,
                "/v1/observations/",
                envelope.Payload,
                ObservationStartProperties),
            ExternalOperation.ObservationStatus =>
                ObservationPath(
                    HttpMethod.Get,
                    envelope.Payload,
                    suffix: string.Empty),
            ExternalOperation.ObservationEvents =>
                ObservationEvents(envelope.Payload),
            ExternalOperation.ObservationRefresh =>
                ObservationPath(
                    HttpMethod.Post,
                    envelope.Payload,
                    suffix: "/refresh"),
            ExternalOperation.ObservationStop =>
                ObservationPath(
                    HttpMethod.Delete,
                    envelope.Payload,
                    suffix: string.Empty),
            ExternalOperation.ActionPreview => JsonBody(
                HttpMethod.Post,
                "/v1/actions/preview",
                envelope.Payload,
                ActionProperties),
            ExternalOperation.ActionExecute => JsonBody(
                HttpMethod.Post,
                "/v1/actions",
                envelope.Payload,
                ActionProperties),
            ExternalOperation.ApprovalGet => ApprovalGet(
                envelope.Payload),
            _ => throw new ExternalProtocolException(
                "EXTERNAL_OPERATION_UNSUPPORTED",
                "The external operation is unsupported.")
        };
    }

    private async Task<byte[]> ReadBoundedResponseAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long declaredLength
            && declaredLength > _options.MaximumResponseBytes)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_UPSTREAM_RESPONSE_TOO_LARGE",
                "The secure host response exceeded the external bound.");
        }

        await using var stream = await content.ReadAsStreamAsync(
            cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(
            Math.Min(_options.MaximumResponseBytes, 64 * 1024));
        var buffer = new byte[Math.Min(
            _options.MaximumResponseBytes,
            64 * 1024)];
        while (true)
        {
            var read = await stream.ReadAsync(
                buffer,
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (output.Length + read > _options.MaximumResponseBytes)
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_UPSTREAM_RESPONSE_TOO_LARGE",
                    "The secure host response exceeded the external bound.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static readonly string[] ObservationStartProperties =
    [
        "schemaVersion", "nativeWindowHandle", "debounceMs",
        "captureTimeoutMs", "journalCapacity", "snapshotCapacity",
        "signalCapacity", "maxConsecutiveFailures", "maxDepth",
        "maxElements", "maxValueLength"
    ];

    private static readonly string[] ActionProperties =
    [
        "schemaVersion", "action", "postcondition", "approvalId"
    ];

    private static HttpRequestMessage CaptureHandle(JsonElement payload)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["nativeWindowHandle"],
            ["nativeWindowHandle"]);
        return Empty(
            HttpMethod.Post,
            $"/v1/snapshots/window/{reader.RequirePositiveInt64("nativeWindowHandle")}");
    }

    private static HttpRequestMessage CaptureMatch(JsonElement payload)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["title", "process"]);
        var title = reader.OptionalString("title", 512);
        var process = reader.OptionalString("process", 260);
        if (title is null && process is null)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_PAYLOAD_INVALID",
                "Capture match requires title or process.");
        }

        return Empty(
            HttpMethod.Post,
            "/v1/snapshots/match" + reader.Query(
            [
                ("title", title),
                ("process", process)
            ]));
    }

    private static HttpRequestMessage SnapshotsList(JsonElement payload)
    {
        var reader = new ExternalPayloadReader(payload, ["limit"]);
        var limit = reader.OptionalInt32("limit", 20, 1, 100);
        return Empty(
            HttpMethod.Get,
            $"/v1/snapshots?limit={limit}");
    }

    private static HttpRequestMessage SnapshotGet(
        JsonElement payload,
        string suffix)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["snapshotId"],
            ["snapshotId"]);
        var snapshotId = Uri.EscapeDataString(
            reader.RequireId("snapshotId", 128));
        return Empty(
            HttpMethod.Get,
            $"/v1/snapshots/{snapshotId}{suffix}");
    }

    private static HttpRequestMessage SnapshotElement(
        JsonElement payload)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["snapshotId", "elementId"],
            ["snapshotId", "elementId"]);
        var snapshotId = Uri.EscapeDataString(
            reader.RequireId("snapshotId", 128));
        var elementId = Uri.EscapeDataString(
            reader.RequireId("elementId", 160));
        return Empty(
            HttpMethod.Get,
            $"/v1/snapshots/{snapshotId}/elements/{elementId}");
    }

    private static HttpRequestMessage ElementSearch(JsonElement payload)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["snapshotId", "q", "role", "limit"]);
        var snapshotId = reader.OptionalString("snapshotId", 128);
        var query = reader.OptionalString("q", 512);
        var role = reader.OptionalString("role", 120);
        var limit = reader.OptionalInt32("limit", 200, 1, 500);
        return Empty(
            HttpMethod.Get,
            "/v1/elements/search" + reader.Query(
            [
                ("snapshotId", snapshotId),
                ("q", query),
                ("role", role),
                ("limit", limit.ToString(
                    System.Globalization.CultureInfo.InvariantCulture))
            ]));
    }

    private static HttpRequestMessage ObservationPath(
        HttpMethod method,
        JsonElement payload,
        string suffix)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["sessionId"],
            ["sessionId"]);
        var sessionId = Uri.EscapeDataString(
            reader.RequireId("sessionId", 128));
        return Empty(
            method,
            $"/v1/observations/{sessionId}{suffix}");
    }

    private static HttpRequestMessage ObservationEvents(
        JsonElement payload)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["sessionId", "after", "limit"],
            ["sessionId"]);
        var sessionId = Uri.EscapeDataString(
            reader.RequireId("sessionId", 128));
        var after = reader.OptionalInt64(
            "after",
            0,
            0,
            long.MaxValue);
        var limit = reader.OptionalInt32(
            "limit",
            200,
            1,
            1000);
        return Empty(
            HttpMethod.Get,
            $"/v1/observations/{sessionId}/events?after={after}&limit={limit}");
    }

    private static HttpRequestMessage ApprovalGet(JsonElement payload)
    {
        var reader = new ExternalPayloadReader(
            payload,
            ["approvalId"],
            ["approvalId"]);
        var approvalId = Uri.EscapeDataString(
            reader.RequireId("approvalId", 128));
        return Empty(
            HttpMethod.Get,
            $"/v1/authorization/approvals/{approvalId}");
    }

    private static HttpRequestMessage JsonBody(
        HttpMethod method,
        string path,
        JsonElement payload,
        IReadOnlyCollection<string> allowed)
    {
        _ = new ExternalPayloadReader(payload, allowed);
        return new HttpRequestMessage(method, path)
        {
            Content = new StringContent(
                payload.GetRawText(),
                new UTF8Encoding(false),
                "application/json")
        };
    }

    private static HttpRequestMessage Empty(
        HttpMethod method,
        string path) =>
        new(method, path);
}
