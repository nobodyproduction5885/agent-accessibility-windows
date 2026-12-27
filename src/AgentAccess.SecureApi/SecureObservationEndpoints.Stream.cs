using System.Globalization;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static async Task StreamAsync(
        HttpContext context,
        string sessionId,
        IUiObservationSessionManager manager,
        IUiWindowSource windows,
        SecureObservationOwnership ownership,
        AgentAccessAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        if (!await CanAccessAsync(
            context,
            sessionId,
            windows,
            ownership,
            authorization,
            manager,
            cancellationToken))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new
            {
                errorCode = "OBSERVATION_NOT_FOUND",
                error = "Observation session was not found."
            }, cancellationToken);
            return;
        }

        if (!TryReadResumeCursor(
            context.Request,
            out var after,
            out var error))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                errorCode = "INVALID_EVENT_CURSOR",
                error
            }, cancellationToken);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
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

                UiObservationEventPage page;
                if (status.IsTerminal)
                {
                    page = manager.ReadEvents(
                        sessionId,
                        after,
                        limit: 200);
                }
                else
                {
                    page = await manager.WaitForEventsAsync(
                        sessionId,
                        after,
                        limit: 200,
                        timeout: TimeSpan.FromSeconds(15),
                        cancellationToken);
                }

                // A stream can outlive its original grant. Reauthorize after
                // every wait and before disclosing any newly retained event.
                if (!await CanAccessAsync(
                    context,
                    sessionId,
                    windows,
                    ownership,
                    authorization,
                    manager,
                    cancellationToken))
                {
                    break;
                }

                if (page.CursorGap)
                {
                    var gap = JsonSerializer.Serialize(new
                    {
                        requestedAfterSequence =
                            page.RequestedAfterSequence,
                        earliestAvailableSequence =
                            page.EarliestAvailableSequence,
                        latestSequence = page.LatestSequence
                    }, SseJson);
                    await context.Response.WriteAsync(
                        $"event: cursor-gap\ndata: {gap}\n\n",
                        cancellationToken);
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
                        cancellationToken);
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
                        cancellationToken);
                }

                await context.Response.Body.FlushAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Client disconnect or host shutdown.
        }
        catch (KeyNotFoundException)
        {
            // Retention pruning ended the stream.
        }
    }

    private static async Task<bool> CanAccessAsync(
        HttpContext context,
        string sessionId,
        IUiWindowSource windows,
        SecureObservationOwnership ownership,
        AgentAccessAuthorizationService authorization,
        IUiObservationSessionManager manager,
        CancellationToken cancellationToken)
    {
        var retained = manager.List();
        PruneOwnership(ownership, retained);
        var status = manager.GetStatus(sessionId);
        if (status is null)
        {
            return false;
        }

        UiWindowCandidate? currentWindow = null;
        if (!status.IsTerminal)
        {
            currentWindow = (await windows.ListWindowsAsync(cancellationToken))
                .FirstOrDefault(candidate =>
                    candidate.NativeWindowHandle == status.NativeWindowHandle);
        }

        return CanAccessResolved(
            context,
            status,
            currentWindow,
            manager.GetLatestSnapshot(sessionId),
            ownership,
            authorization);
    }

    internal static void PruneOwnership(
        SecureObservationOwnership ownership,
        IEnumerable<UiObservationSessionStatus> retainedSessions) =>
        ownership.Prune(retainedSessions.Select(status => status.SessionId));

    internal static bool CanAccessResolved(
        HttpContext context,
        UiObservationSessionStatus status,
        UiWindowCandidate? currentWindow,
        UiSnapshot? latestSnapshot,
        SecureObservationOwnership ownership,
        AgentAccessAuthorizationService authorization,
        DateTimeOffset? now = null)
    {
        var principal = SecureApiContext.Principal(context);
        var evaluatedAt = now ?? DateTimeOffset.UtcNow;
        if (SecureApiValidation.Evaluate(
            authorization,
            principal,
            AgentAccessCapability.AuthorizationManage,
            new AgentAccessTarget(),
            evaluatedAt).Allowed)
        {
            return true;
        }

        if (!ownership.TryGetOwner(
            status.SessionId,
            principal.ClientId,
            out var owner)
            || owner?.AuthorizedTarget.NativeWindowHandle
                != status.NativeWindowHandle)
        {
            return false;
        }

        if (latestSnapshot is not null)
        {
            if (!SecureApiValidation.IsExpectedWindow(
                latestSnapshot,
                status.NativeWindowHandle,
                owner.ProcessId)
                || !SecureApiValidation.Evaluate(
                    authorization,
                    principal,
                    AgentAccessCapability.ObservationManage,
                    SecureAuthorization.SnapshotTarget(latestSnapshot),
                    evaluatedAt).Allowed)
            {
                return false;
            }
        }
        else if (status.IsTerminal)
        {
            return false;
        }

        if (status.IsTerminal)
        {
            return latestSnapshot is not null;
        }

        return currentWindow is not null
            && currentWindow.NativeWindowHandle == status.NativeWindowHandle
            && currentWindow.ProcessId == owner.ProcessId
            && SecureApiValidation.Evaluate(
                authorization,
                principal,
                AgentAccessCapability.ObservationManage,
                SecureAuthorization.WindowTarget(currentWindow),
                evaluatedAt).Allowed;
    }

    internal static bool CanAccessObservationSnapshot(
        HttpContext context,
        string sessionId,
        UiSnapshot snapshot,
        SecureObservationOwnership ownership,
        AgentAccessAuthorizationService authorization,
        DateTimeOffset? now = null)
    {
        var principal = SecureApiContext.Principal(context);
        var evaluatedAt = now ?? DateTimeOffset.UtcNow;
        if (SecureApiValidation.Evaluate(
            authorization,
            principal,
            AgentAccessCapability.AuthorizationManage,
            new AgentAccessTarget(),
            evaluatedAt).Allowed)
        {
            return true;
        }

        return ownership.TryGetOwner(
                sessionId,
                principal.ClientId,
                out var owner)
            && owner is not null
            && SecureApiValidation.IsExpectedWindow(
                snapshot,
                owner.AuthorizedTarget.NativeWindowHandle
                    ?? long.MinValue,
                owner.ProcessId)
            && SecureApiValidation.Evaluate(
                authorization,
                principal,
                AgentAccessCapability.ObservationManage,
                SecureAuthorization.SnapshotTarget(snapshot),
                evaluatedAt).Allowed;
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
        if (!request.Headers.TryGetValue(
            "Last-Event-ID",
            out var values))
        {
            return true;
        }

        return TryParseSingleNonNegative(
            values,
            out cursor,
            out error);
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

        return TryParseSingleNonNegative(
            values,
            out value,
            out error);
    }

    private static bool TryParseSingleNonNegative(
        Microsoft.Extensions.Primitives.StringValues values,
        out long value,
        out string? error)
    {
        value = 0;
        error = null;
        if (values.Count != 1
            || string.IsNullOrEmpty(values[0])
            || !values[0]!.All(character =>
                character is >= '0' and <= '9')
            || !long.TryParse(
                values[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value))
        {
            error =
                "The observation cursor must be one non-negative decimal integer.";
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
            || !values[0]!.All(character =>
                character is >= '0' and <= '9')
            || !int.TryParse(
                values[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out limit)
            || limit is < 1 or > 1000)
        {
            error =
                "The observation event limit must be an integer from 1 through 1000.";
            return false;
        }

        return true;
    }
}
