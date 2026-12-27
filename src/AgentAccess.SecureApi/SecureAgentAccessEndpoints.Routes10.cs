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
    private static void MapSnapshotsGet(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/snapshots/{snapshotId}", (
            HttpContext context,
            string snapshotId,
            IUiStateStore store,
            AgentAccessAuthorizationService authorization) =>
        {
            var snapshot = store.Get(snapshotId);
            if (snapshot is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "SNAPSHOT_NOT_FOUND",
                    error = "Snapshot was not found."
                });
            }

            var decision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.SnapshotRead,
                SecureAuthorization.SnapshotTarget(snapshot));
            return decision.Allowed
                ? Results.Ok(snapshot)
                : SecureAuthorization.Denied(decision);
        });
    }

    private static void MapSnapshotTree(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/snapshots/{snapshotId}/tree", (
            HttpContext context,
            string snapshotId,
            IUiStateStore store,
            AgentAccessAuthorizationService authorization) =>
        {
            var snapshot = store.Get(snapshotId);
            if (snapshot is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "SNAPSHOT_NOT_FOUND",
                    error = "Snapshot was not found."
                });
            }

            var decision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.SnapshotRead,
                SecureAuthorization.SnapshotTarget(snapshot));
            return decision.Allowed
                ? Results.Text(
                    TreeFormatter.Format(snapshot),
                    "text/plain; charset=utf-8")
                : SecureAuthorization.Denied(decision);
        });
    }

}
