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
    private static void MapApprovalsDecision(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/authorization/approvals/{approvalId}/decision", (
            HttpContext context,
            string approvalId,
            DecideAgentAccessApprovalRequest request,
            AgentAccessAuthorizationService authorization,
            AgentAccessApprovalQueue approvals,
            AuthorizationAuditJournal audit) =>
        {
            var principal = SecureApiContext.Principal(context);
            if (!string.Equals(
                request.SchemaVersion,
                AgentAccessAuthorizationVersion.Schema,
                StringComparison.Ordinal))
            {
                return Results.BadRequest(new
                {
                    errorCode = "UNSUPPORTED_AUTHORIZATION_SCHEMA",
                    error = "Unsupported approval request schema."
                });
            }

            var decision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.ApprovalDecide,
                new AgentAccessTarget());
            if (!decision.Allowed)
            {
                return SecureAuthorization.Denied(decision);
            }

            var pending = approvals.Get(
                approvalId,
                DateTimeOffset.UtcNow);
            if (pending is not null
                && string.Equals(
                    pending.RequestingClientId,
                    principal.ClientId,
                    StringComparison.Ordinal))
            {
                return Results.Json(new
                {
                    errorCode = "SELF_APPROVAL_REJECTED",
                    error = "The requesting client cannot decide its own approval."
                }, statusCode: StatusCodes.Status403Forbidden);
            }

            var result = approvals.Decide(
                approvalId,
                principal.ClientId,
                request.Approved,
                request.Note,
                DateTimeOffset.UtcNow);
            SecureAuthorization.Audit(
                audit,
                principal,
                "authorization.approvals.decide",
                AgentAccessCapability.ApprovalDecide,
                request.Approved
                    ? AuthorizationAuditOutcome.Approved
                    : AuthorizationAuditOutcome.Rejected,
                request.Approved
                    ? "APPROVAL_GRANTED"
                    : "APPROVAL_DENIED");
            return Results.Ok(result);
        });
    }

    private static void MapAuditList(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/authorization/audit", (
            HttpContext context,
            AgentAccessAuthorizationService authorization,
            AuthorizationAuditJournal audit) =>
        {
            var principal = SecureApiContext.Principal(context);
            var decision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.AuditRead,
                new AgentAccessTarget());
            if (!decision.Allowed)
            {
                return SecureAuthorization.Denied(decision);
            }

            if (!TryReadNonNegativeLong(
                context.Request.Query,
                "after",
                0,
                out var after)
                || !TryReadPositiveInt(
                    context.Request.Query,
                    "limit",
                    200,
                    1,
                    1_000,
                    out var limit))
            {
                return Results.BadRequest(new
                {
                    errorCode = "INVALID_AUDIT_CURSOR",
                    error = "Audit after must be one non-negative decimal integer and limit must be one integer from 1 through 1000."
                });
            }

            return Results.Ok(audit.Read(after, limit));
        });
    }

}
