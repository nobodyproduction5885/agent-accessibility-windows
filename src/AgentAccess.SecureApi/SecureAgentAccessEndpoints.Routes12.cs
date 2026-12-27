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
    private static void MapActionPreview(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/actions/preview", async (
            HttpContext context,
            SecureUiActionRequest envelope,
            SecureApiRuntimeOptions runtime,
            IUiStateStore store,
            IUiActionPolicy policy,
            UiaElementRegistry registry,
            SecureApiOperationGate operationGate,
            AgentAccessAuthorizationService authorization,
            CancellationToken cancellationToken) =>
        {
            if (!SecureApiValidation.IsSupportedActionEnvelope(envelope))
            {
                return Results.BadRequest(new
                {
                    errorCode = "UNSUPPORTED_AUTHORIZATION_SCHEMA",
                    error = "Unsupported secure action envelope schema."
                });
            }

            await operationGate.WaitAsync(cancellationToken);
            try
            {
                var actionContext = BuildActionContext(
                    runtime,
                    envelope.Action,
                    store,
                    registry);
                var policyDecision = policy.Evaluate(actionContext);
                var target = actionContext.Snapshot is not null
                    && actionContext.Element is not null
                        ? SecureAuthorization.ElementTarget(
                            actionContext.Snapshot,
                            actionContext.Element)
                        : new AgentAccessTarget();
                var authorizationDecision = SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.ActionPreview,
                    target);
                return authorizationDecision.Allowed
                    ? Results.Ok(new
                    {
                        authorization = authorizationDecision,
                        policy = policyDecision,
                        snapshotFound = actionContext.Snapshot is not null,
                        elementFound = actionContext.Element is not null,
                        activeRegistrySnapshotId = registry.CurrentSnapshotId
                    })
                    : SecureAuthorization.Denied(authorizationDecision);
            }
            finally
            {
                operationGate.Release();
            }
        });
    }

    private static void MapActionExecuteRoute(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/actions", ExecuteActionAsync);
    }

}
