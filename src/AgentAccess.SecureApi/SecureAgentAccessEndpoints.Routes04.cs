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
    private static void MapGrantsCreate(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/authorization/grants", (
            HttpContext context,
            CreateAgentAccessGrantRequest request,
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

            var grant = authorization.CreateGrant(request);
            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.grants.create",
                AgentAccessCapability.AuthorizationManage,
                AuthorizationAuditOutcome.Succeeded,
                "GRANT_CREATED");
            return Results.Created(
                $"/v1/authorization/grants/{grant.GrantId}",
                grant);
        });
    }

    private static void MapGrantsDelete(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapDelete("/v1/authorization/grants/{grantId}", (
            HttpContext context,
            string grantId,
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

            var deleted = authorization.DeleteGrant(grantId);
            if (!deleted)
            {
                return Results.NotFound(new
                {
                    errorCode = "GRANT_NOT_FOUND",
                    error = "Grant was not found."
                });
            }

            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.grants.delete",
                AgentAccessCapability.AuthorizationManage,
                AuthorizationAuditOutcome.Succeeded,
                "GRANT_DELETED");
            return Results.NoContent();
        });
    }

}
