using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static void MapProviderHealth(
        IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/provider/health", (
            HttpContext context,
            IProviderHealthSource health,
            AgentAccessAuthorizationService authorization) =>
        {
            var readDecision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.WindowsRead,
                new AgentAccessTarget());
            if (!readDecision.Allowed)
            {
                var adminDecision = SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.AuthorizationManage,
                    new AgentAccessTarget());
                if (!adminDecision.Allowed)
                {
                    return SecureAuthorization.Denied(readDecision);
                }
            }

            return Results.Ok(health.Health);
        });
    }
}
