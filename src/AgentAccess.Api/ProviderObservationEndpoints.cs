using System.Globalization;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Observation;
using AgentAccess.Provider.Supervisor;
using AgentAccess.State;
using AgentAccess.Windows;

namespace AgentAccess.Api;

public static class ObservationEndpoints
{
    private static readonly JsonSerializerOptions SseJson =
        AgentAccessJson.CreateOptions(writeIndented: false);

    public static IServiceCollection AddAgentAccessObservation(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(serviceProvider =>
        {
            var captureOptions =
                serviceProvider.GetRequiredService<UiaSnapshotOptions>();
            return ProviderSupervisorOptions.FromApplicationBaseDirectory() with
            {
                CaptureMaxDepth = captureOptions.MaxDepth,
                CaptureMaxElements = captureOptions.MaxElements,
                CaptureMaxValueLength = captureOptions.MaxValueLength
            };
        });
        services.AddSingleton<ProviderSupervisor>(serviceProvider =>
            new ProviderSupervisor(
                serviceProvider.GetRequiredService<ProviderSupervisorOptions>(),
                registryMirror: serviceProvider.GetRequiredService<
                    UiaElementRegistry>()));
        services.AddSingleton<ProviderRuntimeFacade>(serviceProvider =>
            new ProviderRuntimeFacade(
                serviceProvider.GetRequiredService<ProviderSupervisor>()));

        // These registrations intentionally occur after the compatibility
        // host's original in-process registrations. The last interface
        // registration is authoritative while concrete legacy types remain
        // available only for registry mirroring and regression diagnostics.
        services.AddSingleton<IUiSnapshotSource>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IUiWindowSource>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IUiActionBroker>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IUiObservationSnapshotSource>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IUiObservationSignalSourceFactory>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IUiObservationWindowProbe>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IProviderHealthSource>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IProviderSnapshotMetadataSource>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());
        services.AddSingleton<IUiActionRegistryState>(serviceProvider =>
            serviceProvider.GetRequiredService<ProviderRuntimeFacade>());

        services.AddSingleton<IUiObservationSessionManager>(serviceProvider =>
            new UiObservationSessionManager(
                serviceProvider.GetRequiredService<IUiObservationSnapshotSource>(),
                serviceProvider.GetRequiredService<IUiObservationSignalSourceFactory>(),
                serviceProvider.GetRequiredService<IUiObservationWindowProbe>(),
                serviceProvider.GetRequiredService<IUiSnapshotDiffer>(),
                new UiObservationManagerOptions(
                    MaximumSessions: 16,
                    MaximumTerminalSessions: 32)));
        return services;
    }

    public static IEndpointRouteBuilder MapAgentAccessObservationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/v1/provider/health", (
            IProviderHealthSource health) => Results.Ok(health.Health));

        var group = endpoints.MapGroup("/v1/observations");
        group.MapGet("/", (IUiObservationSessionManager manager) =>
            Results.Ok(manager.List()));
        MapStart(group);
        MapStatus(group);
        MapRefresh(group);
        MapStop(group);
        MapEvents(group);
        MapSnapshots(group);
        group.MapGet("/{sessionId}/stream", StreamEventsAsync);
        return endpoints;
    }

    private static void MapStart(RouteGroupBuilder group)
    {
        group.MapPost("/", async (
            UiObservationStartRequest request,
            IUiObservationSessionManager manager,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var status = await manager.StartAsync(
                    request,
                    cancellationToken).ConfigureAwait(false);
                return Results.Created(
                    $"/v1/observations/{status.SessionId}",
                    status);
            }
            catch (UiObservationValidationException ex)
            {
                return Problem(
                    StatusCodes.Status400BadRequest,
                    ex.ErrorCode,
                    ex.Message);
            }
            catch (UiObservationConflictException ex)
            {
                return Problem(
                    StatusCodes.Status409Conflict,
                    ex.ErrorCode,
                    ex.Message);
            }
            catch (UiObservationWindowUnavailableException ex)
            {
                return Problem(
                    StatusCodes.Status410Gone,
                    "WINDOW_UNAVAILABLE",
                    ex.Message);
            }
            catch (TimeoutException)
            {
                return Problem(
                    StatusCodes.Status504GatewayTimeout,
                    "PROVIDER_REQUEST_TIMEOUT",
                    "The isolated provider exceeded its bounded observation startup deadline.");
            }
        });
    }

    private static void MapStatus(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}", (
            string sessionId,
            IUiObservationSessionManager manager) =>
            manager.GetStatus(sessionId) is { } status
                ? Results.Ok(status)
                : Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_NOT_FOUND",
                    "Observation session was not found or has expired."));
    }

    private static void MapRefresh(RouteGroupBuilder group)
    {
        group.MapPost("/{sessionId}/refresh", (
            string sessionId,
            IUiObservationSessionManager manager) =>
        {
            if (manager.GetStatus(sessionId) is null)
            {
                return Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_NOT_FOUND",
                    "Observation session was not found or has expired.");
            }

            return manager.RequestRefresh(sessionId)
                ? Results.Accepted(
                    $"/v1/observations/{sessionId}",
                    new { sessionId, accepted = true })
                : Problem(
                    StatusCodes.Status409Conflict,
                    "OBSERVATION_NOT_RUNNING",
                    "Only a starting or running observation can be refreshed.");
        });
    }

    private static void MapStop(RouteGroupBuilder group)
    {
        group.MapDelete("/{sessionId}", async (
            string sessionId,
            IUiObservationSessionManager manager,
            CancellationToken cancellationToken) =>
        {
            var status = await manager.StopAsync(
                sessionId,
                cancellationToken).ConfigureAwait(false);
            return status is null
                ? Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_NOT_FOUND",
                    "Observation session was not found or has expired.")
                : Results.Ok(status);
        });
    }

    private static void MapEvents(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}/events", (
            string sessionId,
            HttpRequest request,
            IUiObservationSessionManager manager) =>
        {
            if (manager.GetStatus(sessionId) is null)
            {
                return Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_NOT_FOUND",
                    "Observation session was not found or has expired.");
            }

            if (!TryReadCursor(
                request.Query,
                "after",
                0,
                out var after,
                out var cursorError))
            {
                return Problem(
                    StatusCodes.Status400BadRequest,
                    "INVALID_EVENT_CURSOR",
                    cursorError!);
            }

            if (!TryReadLimit(
                request.Query,
                out var limit,
                out var limitError))
            {
                return Problem(
                    StatusCodes.Status400BadRequest,
                    "INVALID_EVENT_LIMIT",
                    limitError!);
            }

            try
            {
                return Results.Ok(manager.ReadEvents(
                    sessionId,
                    after,
                    limit));
            }
            catch (UiObservationValidationException ex)
            {
                return Problem(
                    StatusCodes.Status400BadRequest,
                    ex.ErrorCode,
                    ex.Message);
            }
            catch (KeyNotFoundException)
            {
                return Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_NOT_FOUND",
                    "Observation session was not found or has expired.");
            }
        });
    }

    private static void MapSnapshots(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}/snapshots/latest", (
            string sessionId,
            IUiObservationSessionManager manager) =>
        {
            if (manager.GetStatus(sessionId) is null)
            {
                return Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_NOT_FOUND",
                    "Observation session was not found or has expired.");
            }

            return manager.GetLatestSnapshot(sessionId) is { } snapshot
                ? Results.Ok(snapshot)
                : Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_SNAPSHOT_NOT_FOUND",
                    "The session has not produced a snapshot yet.");
        });

        group.MapGet("/{sessionId}/snapshots/{snapshotId}", (
            string sessionId,
            string snapshotId,
            IUiObservationSessionManager manager) =>
        {
            if (manager.GetStatus(sessionId) is null)
            {
                return Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_NOT_FOUND",
                    "Observation session was not found or has expired.");
            }

            return manager.GetSnapshot(sessionId, snapshotId) is { } snapshot
                ? Results.Ok(snapshot)
                : Problem(
                    StatusCodes.Status404NotFound,
                    "OBSERVATION_SNAPSHOT_NOT_FOUND",
                    "The referenced observation snapshot is unavailable or expired.");
        });
    }

    private static async Task StreamEventsAsync(
        HttpContext context,
        string sessionId,
        IUiObservationSessionManager manager,
        CancellationToken cancellationToken)
    {
        if (manager.GetStatus(sessionId) is null)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status404NotFound,
                "OBSERVATION_NOT_FOUND",
                "Observation session was not found or has expired.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!TryReadResumeCursor(
            context.Request,
            out var after,
            out var cursorError))
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status400BadRequest,
                "INVALID_EVENT_CURSOR",
                cursorError!,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var status = manager.GetStatus(sessionId);
                if (status is null)
                {
                    break;
                }

                var page = status.IsTerminal
                    ? manager.ReadEvents(sessionId, after, limit: 200)
                    : await manager.WaitForEventsAsync(
                        sessionId,
                        after,
                        limit: 200,
                        timeout: TimeSpan.FromSeconds(15),
                        cancellationToken).ConfigureAwait(false);

                if (page.CursorGap)
                {
                    var gap = JsonSerializer.Serialize(new
                    {
                        requestedAfterSequence = page.RequestedAfterSequence,
                        earliestAvailableSequence = page.EarliestAvailableSequence,
                        latestSequence = page.LatestSequence
                    }, SseJson);
                    await context.Response.WriteAsync(
                        $"event: cursor-gap\ndata: {gap}\n\n",
                        cancellationToken).ConfigureAwait(false);
                }

                foreach (var item in page.Events)
                {
                    var eventName = JsonNamingPolicy.CamelCase.ConvertName(
                        item.Kind.ToString());
                    var data = JsonSerializer.Serialize(item, SseJson);
                    await context.Response.WriteAsync(
                        $"id: {item.Sequence.ToString(CultureInfo.InvariantCulture)}\n"
                        + $"event: {eventName}\n"
                        + $"data: {data}\n\n",
                        cancellationToken).ConfigureAwait(false);
                    after = item.Sequence;
                }

                var current = manager.GetStatus(sessionId);
                if (page.Events.Count == 0)
                {
                    if (current is null || current.IsTerminal)
                    {
                        break;
                    }

                    await context.Response.WriteAsync(
                        ": heartbeat\n\n",
                        cancellationToken).ConfigureAwait(false);
                }

                await context.Response.Body.FlushAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Client disconnect or host shutdown.
        }
        catch (KeyNotFoundException)
        {
            // Bounded terminal retention ended the stream.
        }
    }

    private static bool TryReadResumeCursor(
        HttpRequest request,
        out long cursor,
        out string? error)
    {
        if (request.Query.ContainsKey("after"))
        {
            return TryReadCursor(
                request.Query,
                "after",
                0,
                out cursor,
                out error);
        }

        cursor = 0;
        error = null;
        if (!request.Headers.TryGetValue("Last-Event-ID", out var values))
        {
            return true;
        }

        return TryParseNonNegative(values, out cursor, out error);
    }

    private static bool TryReadCursor(
        IQueryCollection query,
        string name,
        long fallback,
        out long value,
        out string? error)
    {
        value = fallback;
        error = null;
        if (!query.TryGetValue(name, out var values))
        {
            return true;
        }

        return TryParseNonNegative(values, out value, out error);
    }

    private static bool TryParseNonNegative(
        Microsoft.Extensions.Primitives.StringValues values,
        out long value,
        out string? error)
    {
        value = 0;
        error = null;
        if (values.Count != 1
            || string.IsNullOrEmpty(values[0])
            || !values[0]!.All(character => character is >= '0' and <= '9')
            || !long.TryParse(
                values[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value))
        {
            error = "The observation cursor must be one non-negative decimal integer.";
            return false;
        }

        return true;
    }

    private static bool TryReadLimit(
        IQueryCollection query,
        out int limit,
        out string? error)
    {
        limit = 200;
        error = null;
        if (!query.TryGetValue("limit", out var values))
        {
            return true;
        }

        if (values.Count != 1
            || string.IsNullOrEmpty(values[0])
            || !values[0]!.All(character => character is >= '0' and <= '9')
            || !int.TryParse(
                values[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out limit)
            || limit is < 1 or > 1000)
        {
            error = "The observation event limit must be an integer from 1 through 1000.";
            return false;
        }

        return true;
    }

    private static async Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string errorCode,
        string error,
        CancellationToken cancellationToken)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(
            new { errorCode, error },
            cancellationToken).ConfigureAwait(false);
    }

    private static IResult Problem(
        int statusCode,
        string errorCode,
        string error) =>
        Results.Json(
            new { errorCode, error },
            statusCode: statusCode);
}
