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
    private static void MapWindowsList(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/windows", async (
            HttpContext context,
            IUiWindowSource source,
            AgentAccessAuthorizationService authorization,
            AuthorizationAuditJournal audit,
            CancellationToken cancellationToken) =>
        {
            var principal = SecureApiContext.Principal(context);
            var windows = await source.ListWindowsAsync(cancellationToken);
            var allowed = windows
                .Where(window => SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.WindowsRead,
                    SecureAuthorization.WindowTarget(window)).Allowed)
                .ToArray();
            SecureAuthorization.Audit(
                audit,
                principal,
                "windows.list",
                AgentAccessCapability.WindowsRead,
                AuthorizationAuditOutcome.Succeeded,
                "AUTHORIZED_WINDOWS_LISTED");
            return Results.Ok(allowed);
        });
    }

    private static void MapSnapshotsActiveRejected(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/snapshots/active", () =>
            Results.BadRequest(new
            {
                errorCode = "EXACT_TARGET_REQUIRED",
                error = "Secure capture requires an exact authorized handle or an unambiguous authorized selector."
            }));
    }

}
