using System.Globalization;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static void MapLatestSnapshot(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}/snapshots/latest", async (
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

            var snapshot = manager.GetLatestSnapshot(sessionId);
            if (snapshot is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "OBSERVATION_SNAPSHOT_NOT_FOUND",
                    error = "The session has not produced a retained snapshot."
                });
            }

            return CanAccessObservationSnapshot(
                context,
                sessionId,
                snapshot,
                ownership,
                authorization)
                    ? Results.Ok(snapshot)
                    : Results.NotFound(new
                    {
                        errorCode = "OBSERVATION_SNAPSHOT_NOT_FOUND",
                        error = "Observation snapshot was not found or expired."
                    });
        });
    }

    private static void MapSnapshot(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}/snapshots/{snapshotId}", async (
            HttpContext context,
            string sessionId,
            string snapshotId,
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

            var snapshot = manager.GetSnapshot(sessionId, snapshotId);
            if (snapshot is null
                || !CanAccessObservationSnapshot(
                    context,
                    sessionId,
                    snapshot,
                    ownership,
                    authorization))
            {
                return Results.NotFound(new
                {
                    errorCode = "OBSERVATION_SNAPSHOT_NOT_FOUND",
                    error = "Observation snapshot was not found or expired."
                });
            }

            return Results.Ok(snapshot);
        });
    }

}
