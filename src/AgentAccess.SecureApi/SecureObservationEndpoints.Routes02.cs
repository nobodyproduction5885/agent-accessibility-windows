using System.Globalization;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static void MapStatus(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}", async (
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

            return manager.GetStatus(sessionId) is { } status
                ? Results.Ok(status)
                : Results.NotFound(new
                {
                    errorCode = "OBSERVATION_NOT_FOUND",
                    error = "Observation session was not found or expired."
                });
        });
    }

    private static void MapRefresh(RouteGroupBuilder group)
    {
        group.MapPost("/{sessionId}/refresh", async (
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

            return manager.RequestRefresh(sessionId)
                ? Results.Accepted(
                    $"/v1/observations/{sessionId}",
                    new { sessionId, accepted = true })
                : Results.Json(new
                {
                    errorCode = "OBSERVATION_NOT_RUNNING",
                    error = "Only a starting or running session can be refreshed."
                }, statusCode: StatusCodes.Status409Conflict);
        });
    }

}
