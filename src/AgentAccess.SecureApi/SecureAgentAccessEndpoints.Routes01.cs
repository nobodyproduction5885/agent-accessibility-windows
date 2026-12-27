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
    private static void MapWhoAmI(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/authorization/whoami", (
            HttpContext context,
            AgentAccessAuthorizationService authorization) =>
        {
            var principal = SecureApiContext.Principal(context);
            var document = authorization.Snapshot();
            var grants = document.Grants
                .Where(grant => string.Equals(
                    grant.ClientId,
                    principal.ClientId,
                    StringComparison.Ordinal))
                .ToArray();
            return Results.Ok(new
            {
                principal,
                grants,
                schemaVersion = AgentAccessAuthorizationVersion.Schema
            });
        });
    }

    private static void MapClientsList(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/authorization/clients", (
            HttpContext context,
            AgentAccessAuthorizationService authorization,
            AuthorizationAuditJournal audit) =>
        {
            var principal = SecureApiContext.Principal(context);
            var decision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.AuthorizationManage,
                new AgentAccessTarget());
            if (!decision.Allowed)
            {
                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "authorization.clients.list",
                    AgentAccessCapability.AuthorizationManage,
                    AuthorizationAuditOutcome.Denied,
                    decision.ReasonCode);
                return SecureAuthorization.Denied(decision);
            }

            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.clients.list",
                AgentAccessCapability.AuthorizationManage,
                AuthorizationAuditOutcome.Succeeded,
                "CLIENTS_LISTED");
            return Results.Ok(authorization.ListClients());
        });
    }

}
