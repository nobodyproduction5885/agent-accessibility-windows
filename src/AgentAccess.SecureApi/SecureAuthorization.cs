using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.SecureApi;

internal static class SecureAuthorization
{
    public static AgentAccessAuthorizationDecision Evaluate(
        HttpContext context,
        AgentAccessAuthorizationService service,
        AgentAccessCapability capability,
        AgentAccessTarget target) =>
        service.Evaluate(
            new AgentAccessAuthorizationContext(
                SecureApiContext.Principal(context),
                capability,
                target),
            DateTimeOffset.UtcNow);

    public static IResult Denied(
        AgentAccessAuthorizationDecision decision) =>
        Results.Json(new
        {
            authorization = decision,
            errorCode = decision.ReasonCode,
            error = decision.Reason
        }, statusCode: StatusCodes.Status403Forbidden);

    public static AgentAccessTarget WindowTarget(
        UiWindowCandidate candidate) =>
        new(
            candidate.ProcessName,
            candidate.Title,
            candidate.NativeWindowHandle);

    public static AgentAccessTarget SnapshotTarget(
        UiSnapshot snapshot) =>
        new(
            snapshot.Window.ProcessName,
            snapshot.Window.Title,
            snapshot.Window.NativeWindowHandle);

    public static AgentAccessTarget ElementTarget(
        UiSnapshot snapshot,
        UiElement element,
        UiActionKind? action = null,
        UiActionRisk? risk = null) =>
        new(
            snapshot.Window.ProcessName,
            snapshot.Window.Title,
            snapshot.Window.NativeWindowHandle,
            element.Role,
            element.AutomationId,
            element.ClassName,
            action,
            risk);

    public static void Audit(
        AuthorizationAuditJournal journal,
        AgentAccessPrincipal principal,
        string operation,
        AgentAccessCapability capability,
        AuthorizationAuditOutcome outcome,
        string reasonCode,
        AgentAccessTarget? target = null,
        string? errorCode = null,
        double? durationMs = null,
        string? idempotencyKey = null)
    {
        var targetHash = target is null
            ? null
            : AuthorizationRequestDigest.TargetHash(target);
        journal.Append(sequence => new AgentAccessAuditEvent(
            sequence,
            DateTimeOffset.UtcNow,
            principal.ClientId,
            operation,
            capability,
            outcome,
            reasonCode,
            target?.ProcessName,
            targetHash,
            target?.Action,
            target?.Risk,
            errorCode,
            durationMs,
            string.IsNullOrWhiteSpace(idempotencyKey)
                ? null
                : AgentAccessCredentialHasher.HashForAudit(idempotencyKey)));
    }
}
