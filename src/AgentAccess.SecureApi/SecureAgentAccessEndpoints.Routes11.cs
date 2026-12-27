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
    private static void MapSnapshotElement(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
            "/v1/snapshots/{snapshotId}/elements/{elementId}",
            (
                HttpContext context,
                string snapshotId,
                string elementId,
                IUiStateStore store,
                AgentAccessAuthorizationService authorization) =>
            {
                var snapshot = store.Get(snapshotId);
                var element = snapshot?.Find(elementId);
                if (snapshot is null || element is null)
                {
                    return Results.NotFound(new
                    {
                        errorCode = "ELEMENT_NOT_FOUND",
                        error = "Element or snapshot was not found."
                    });
                }

                var decision = SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.SnapshotRead,
                    SecureAuthorization.ElementTarget(snapshot, element));
                return decision.Allowed
                    ? Results.Ok(element)
                    : SecureAuthorization.Denied(decision);
            });
    }

    private static void MapElementsSearch(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/elements/search", (
            HttpContext context,
            string? snapshotId,
            string? q,
            string? role,
            int? limit,
            IUiStateStore store,
            AgentAccessAuthorizationService authorization) =>
        {
            var principal = SecureApiContext.Principal(context);
            var now = DateTimeOffset.UtcNow;
            var snapshot = string.IsNullOrWhiteSpace(snapshotId)
                ? store.Recent.FirstOrDefault(candidate =>
                    SecureApiValidation.HasElementSearchAccess(
                        authorization,
                        principal,
                        candidate,
                        now))
                : store.Get(snapshotId);
            if (snapshot is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "SNAPSHOT_NOT_FOUND",
                    error = "Capture or reference an authorized snapshot first."
                });
            }

            if (!SecureApiValidation.HasElementSearchAccess(
                authorization,
                principal,
                snapshot,
                now))
            {
                return Results.NotFound(new
                {
                    errorCode = "SNAPSHOT_NOT_FOUND",
                    error = "Capture or reference an authorized snapshot first."
                });
            }

            IEnumerable<UiElement> query = snapshot.Elements;
            if (!string.IsNullOrWhiteSpace(role))
            {
                query = query.Where(element => string.Equals(
                    element.Role,
                    role,
                    StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                query = query.Where(element =>
                    element.Name.Contains(
                        q,
                        StringComparison.OrdinalIgnoreCase)
                    || element.AutomationId.Contains(
                        q,
                        StringComparison.OrdinalIgnoreCase)
                    || element.ClassName.Contains(
                        q,
                        StringComparison.OrdinalIgnoreCase)
                    || (element.Value?.Contains(
                        q,
                        StringComparison.OrdinalIgnoreCase) ?? false));
            }

            var safeLimit = Math.Clamp(limit ?? 200, 1, 500);
            var elements = SecureApiValidation.FilterAuthorizedElements(
                authorization,
                principal,
                snapshot,
                query,
                safeLimit,
                now);
            return Results.Ok(new { snapshotId = snapshot.Id, elements });
        });
    }

}
