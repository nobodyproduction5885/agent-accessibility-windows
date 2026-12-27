using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Policy;
using AgentAccess.State;
using AgentAccess.Windows;

namespace AgentAccess.SecureApi;

internal static partial class SecureAgentAccessEndpoints
{
    private static void MapSnapshotsList(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/snapshots", (
            HttpContext context,
            int? limit,
            IUiStateStore store,
            AgentAccessAuthorizationService authorization) =>
        {
            var safeLimit = Math.Clamp(limit ?? 20, 1, 100);
            var snapshots = store.Recent
                .Where(snapshot => SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.SnapshotRead,
                    SecureAuthorization.SnapshotTarget(snapshot)).Allowed)
                .Take(safeLimit)
                .ToArray();
            return Results.Ok(snapshots);
        });
    }

    private static void MapSnapshotsLatest(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/snapshots/latest", (
            HttpContext context,
            IUiStateStore store,
            AgentAccessAuthorizationService authorization) =>
        {
            var snapshot = store.Recent.FirstOrDefault(candidate =>
                SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.SnapshotRead,
                    SecureAuthorization.SnapshotTarget(candidate)).Allowed);
            return snapshot is null
                ? Results.NotFound(new
                {
                    errorCode = "SNAPSHOT_NOT_FOUND",
                    error = "No retained snapshot is authorized for this client."
                })
                : Results.Ok(snapshot);
        });
    }

}
