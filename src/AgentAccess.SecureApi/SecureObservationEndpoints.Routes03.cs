using System.Globalization;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static void MapStop(RouteGroupBuilder group)
    {
        group.MapDelete("/{sessionId}", async (
            HttpContext context,
            string sessionId,
            IUiObservationSessionManager manager,
            IUiWindowSource windows,
            SecureObservationOwnership ownership,
            AgentAccessAuthorizationService authorization,
            AuthorizationAuditJournal audit,
            CancellationToken cancellationToken) =>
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
                return Results.NotFound(new
                {
                    errorCode = "OBSERVATION_NOT_FOUND",
                    error = "Observation session was not found."
                });
            }

            var status = await manager.StopAsync(
                sessionId,
                cancellationToken);
            PruneOwnership(ownership, manager.List());
            var principal = SecureApiContext.Principal(context);
            SecureAuthorization.Audit(
                audit,
                principal,
                "observations.stop",
                AgentAccessCapability.ObservationManage,
                AuthorizationAuditOutcome.Succeeded,
                "OBSERVATION_STOPPED");
            return status is null
                ? Results.NotFound(new
                {
                    errorCode = "OBSERVATION_NOT_FOUND",
                    error = "Observation session was not found or expired."
                })
                : Results.Ok(status);
        });
    }

    private static void MapEvents(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}/events", async (
            HttpContext context,
            string sessionId,
            IUiObservationSessionManager manager,
            IUiWindowSource windows,
            SecureObservationOwnership ownership,
            AgentAccessAuthorizationService authorization,
            CancellationToken cancellationToken) =>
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
                return Results.NotFound(new
                {
                    errorCode = "OBSERVATION_NOT_FOUND",
                    error = "Observation session was not found."
                });
            }

            if (!TryReadCursor(
                context.Request.Query,
                "after",
                0,
                out var after,
                out var cursorError))
            {
                return Results.BadRequest(new
                {
                    errorCode = "INVALID_EVENT_CURSOR",
                    error = cursorError
                });
            }

            if (!TryReadLimit(
                context.Request.Query,
                out var limit,
                out var limitError))
            {
                return Results.BadRequest(new
                {
                    errorCode = "INVALID_EVENT_LIMIT",
                    error = limitError
                });
            }

            try
            {
                return Results.Ok(
                    manager.ReadEvents(sessionId, after, limit));
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new
                {
                    errorCode = "OBSERVATION_NOT_FOUND",
                    error = "Observation session was not found or expired."
                });
            }
        });
    }

}
