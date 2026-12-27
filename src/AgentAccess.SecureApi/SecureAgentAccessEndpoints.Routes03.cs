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
    private static void MapClientsRotate(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/authorization/clients/{clientId}/rotate-secret", (
            HttpContext context,
            string clientId,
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
                    "authorization.clients.rotate-secret",
                    AgentAccessCapability.AuthorizationManage,
                    AuthorizationAuditOutcome.Denied,
                    decision.ReasonCode);
                return SecureAuthorization.Denied(decision);
            }

            if (string.Equals(
                principal.ClientId,
                clientId,
                StringComparison.Ordinal))
            {
                return Results.BadRequest(new
                {
                    errorCode = "SELF_ROTATION_REJECTED",
                    error = "Use the direct local admin CLI to rotate the current client's secret."
                });
            }

            var issued = authorization.RotateClientSecret(clientId);
            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.clients.rotate-secret",
                AgentAccessCapability.AuthorizationManage,
                AuthorizationAuditOutcome.Succeeded,
                "CLIENT_SECRET_ROTATED");
            return Results.Ok(issued);
        });
    }

    private static void MapGrantsList(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/authorization/grants", (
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
                return SecureAuthorization.Denied(decision);
            }

            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.grants.list",
                AgentAccessCapability.AuthorizationManage,
                AuthorizationAuditOutcome.Succeeded,
                "GRANTS_LISTED");
            return Results.Ok(authorization.ListGrants());
        });
    }

}
