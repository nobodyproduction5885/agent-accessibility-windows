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
    private static void MapClientsCreate(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/authorization/clients", (
            HttpContext context,
            CreateAgentAccessClientRequest request,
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
                    "authorization.clients.create",
                    AgentAccessCapability.AuthorizationManage,
                    AuthorizationAuditOutcome.Denied,
                    decision.ReasonCode);
                return SecureAuthorization.Denied(decision);
            }

            var issued = authorization.CreateClient(request);
            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.clients.create",
                AgentAccessCapability.AuthorizationManage,
                AuthorizationAuditOutcome.Succeeded,
                "CLIENT_CREATED");
            return Results.Created(
                $"/v1/authorization/clients/{issued.ClientId}",
                issued);
        });
    }

    private static void MapClientsDisable(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/authorization/clients/{clientId}/disable", (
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
                    "authorization.clients.disable",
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
                    errorCode = "SELF_DISABLE_REJECTED",
                    error = "A client cannot disable itself through the API."
                });
            }

            var client = authorization.DisableClient(
                clientId,
                DateTimeOffset.UtcNow);
            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.clients.disable",
                AgentAccessCapability.AuthorizationManage,
                AuthorizationAuditOutcome.Succeeded,
                "CLIENT_DISABLED");
            return Results.Ok(client);
        });
    }

}
