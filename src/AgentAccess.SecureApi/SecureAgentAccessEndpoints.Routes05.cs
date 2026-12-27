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
    private static void MapApprovalsList(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/authorization/approvals", (
            HttpContext context,
            AgentAccessAuthorizationService authorization,
            AgentAccessApprovalQueue approvals,
            AuthorizationAuditJournal audit) =>
        {
            var principal = SecureApiContext.Principal(context);
            var decision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.ApprovalRead,
                new AgentAccessTarget());
            if (!decision.Allowed)
            {
                return SecureAuthorization.Denied(decision);
            }

            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.approvals.list",
                AgentAccessCapability.ApprovalRead,
                AuthorizationAuditOutcome.Succeeded,
                "APPROVALS_LISTED");
            return Results.Ok(approvals.ListPending(DateTimeOffset.UtcNow));
        });
    }

    private static void MapApprovalsGet(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/authorization/approvals/{approvalId}", (
            HttpContext context,
            string approvalId,
            AgentAccessAuthorizationService authorization,
            AgentAccessApprovalQueue approvals,
            AuthorizationAuditJournal audit) =>
        {
            var principal = SecureApiContext.Principal(context);
            var record = approvals.Get(
                approvalId,
                DateTimeOffset.UtcNow);
            if (record is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "APPROVAL_NOT_FOUND",
                    error = "Approval request was not found or expired."
                });
            }

            var canReadAll = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.ApprovalRead,
                new AgentAccessTarget()).Allowed;
            if (!canReadAll
                && !string.Equals(
                    record.RequestingClientId,
                    principal.ClientId,
                    StringComparison.Ordinal))
            {
                return Results.NotFound(new
                {
                    errorCode = "APPROVAL_NOT_FOUND",
                    error = "Approval request was not found or expired."
                });
            }

            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.approvals.get",
                AgentAccessCapability.ApprovalRead,
                AuthorizationAuditOutcome.Succeeded,
                "APPROVAL_READ");
            return Results.Ok(record);
        });
    }

}
