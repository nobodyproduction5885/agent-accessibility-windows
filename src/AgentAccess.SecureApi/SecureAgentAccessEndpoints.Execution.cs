using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentAccess.Api;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Policy;
using AgentAccess.State;
using AgentAccess.Windows;

namespace AgentAccess.SecureApi;

internal static partial class SecureAgentAccessEndpoints
{
    private static async Task<IResult> ExecuteActionAsync(
        HttpContext context,
        SecureUiActionRequest envelope,
        SecureApiRuntimeOptions runtime,
        IUiStateStore store,
        IUiActionPolicy policy,
        IUiActionBroker broker,
        IUiWindowSource source,
        UiaElementRegistry registry,
        IUiActionRegistryState registryState,
        SecureApiOperationGate operationGate,
        AgentAccessAuthorizationService authorization,
        AgentAccessApprovalQueue approvals,
        BoundedIdempotencyStore idempotency,
        AuthorizationAuditJournal audit,
        CancellationToken cancellationToken)
    {
        var principal = SecureApiContext.Principal(context);
        if (!SecureApiValidation.IsSupportedActionEnvelope(envelope))
        {
            return Results.BadRequest(new
            {
                errorCode = "UNSUPPORTED_AUTHORIZATION_SCHEMA",
                error = "Unsupported secure action envelope schema."
            });
        }

        var digestEnvelope = envelope with { ApprovalId = null };
        var requestDigest = AuthorizationRequestDigest.Compute(
            digestEnvelope);
        var idempotencyKey = ReadSingleHeader(
            context.Request,
            SecureApiHeaders.IdempotencyKey);
        if (idempotencyKey is not null)
        {
            IdempotencyBeginResult preflight;
            try
            {
                preflight = SecureApiValidation.InspectIdempotencyPreflight(
                    idempotency,
                    principal.ClientId,
                    idempotencyKey,
                    requestDigest,
                    DateTimeOffset.UtcNow);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new
                {
                    errorCode = "INVALID_IDEMPOTENCY_KEY",
                    error = ex.Message
                });
            }

            if (preflight.Status == IdempotencyBeginStatus.Conflict)
            {
                return Results.Json(new
                {
                    errorCode = "IDEMPOTENCY_CONFLICT",
                    error = "The key was already used for a different request."
                }, statusCode: StatusCodes.Status409Conflict);
            }

            if (preflight.Status == IdempotencyBeginStatus.InProgress)
            {
                return Results.Json(new
                {
                    errorCode = "IDEMPOTENCY_IN_PROGRESS",
                    error = "The same request is already executing."
                }, statusCode: StatusCodes.Status409Conflict);
            }
        }

        await operationGate.WaitAsync(cancellationToken);
        try
        {
            if (!string.Equals(
                envelope.SchemaVersion,
                AgentAccessAuthorizationVersion.Schema,
                StringComparison.Ordinal))
            {
                return Results.BadRequest(new
                {
                    errorCode = "UNSUPPORTED_AUTHORIZATION_SCHEMA",
                    error = "Unsupported secure action envelope schema."
                });
            }

            if (idempotencyKey is not null)
            {
                IdempotencyBeginResult inspected;
                try
                {
                    inspected = idempotency.Inspect(
                        principal.ClientId,
                        idempotencyKey,
                        requestDigest,
                        DateTimeOffset.UtcNow);
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "INVALID_IDEMPOTENCY_KEY",
                        error = ex.Message
                    });
                }

                if (inspected.Status == IdempotencyBeginStatus.Conflict)
                {
                    return Results.Json(new
                    {
                        errorCode = "IDEMPOTENCY_CONFLICT",
                        error = "The key was already used for a different request."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                if (inspected.Status == IdempotencyBeginStatus.InProgress)
                {
                    return Results.Json(new
                    {
                        errorCode = "IDEMPOTENCY_IN_PROGRESS",
                        error = "The same request is already executing."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                if (inspected.Status == IdempotencyBeginStatus.Replay)
                {
                    var replaySnapshot = store.Get(envelope.Action.SnapshotId);
                    var replayElement = replaySnapshot?.Find(
                        envelope.Action.ElementId);
                    if (replaySnapshot is null || replayElement is null)
                    {
                        return Results.Json(new
                        {
                            errorCode = "IDEMPOTENCY_REPLAY_TARGET_EXPIRED",
                            error = "The completed response exists, but its authorization target is no longer retained."
                        }, statusCode: StatusCodes.Status409Conflict);
                    }

                    var replayTarget = SecureAuthorization.ElementTarget(
                        replaySnapshot,
                        replayElement,
                        envelope.Action.Action);
                    var replayAuthorization = SecureAuthorization.Evaluate(
                        context,
                        authorization,
                        AgentAccessCapability.ActionExecute,
                        replayTarget);
                    if (replayAuthorization.Decision
                        == AuthorizationDecisionKind.Deny)
                    {
                        return SecureAuthorization.Denied(
                            replayAuthorization);
                    }

                    SecureAuthorization.Audit(
                        audit,
                        principal,
                        "actions.execute",
                        AgentAccessCapability.ActionExecute,
                        AuthorizationAuditOutcome.Replayed,
                        "IDEMPOTENT_REPLAY",
                        replayTarget,
                        idempotencyKey: idempotencyKey);
                    return Results.Content(
                        inspected.ResponseJson!,
                        "application/json",
                        Encoding.UTF8,
                        inspected.StatusCode);
                }
            }

            var actionContext = BuildActionContext(
                runtime,
                envelope.Action,
                store,
                registry);
            if (actionContext.Snapshot is null
                || actionContext.Element is null)
            {
                return Results.Json(new
                {
                    errorCode = "ACTION_TARGET_UNAVAILABLE",
                    error = "The action snapshot or element is unavailable."
                }, statusCode: StatusCodes.Status409Conflict);
            }

            // Evaluate policy to classify risk, but authorize the client before
            // disclosing detailed UI-policy state for the referenced target.
            var policyDecision = policy.Evaluate(actionContext);
            var target = SecureAuthorization.ElementTarget(
                actionContext.Snapshot,
                actionContext.Element,
                envelope.Action.Action,
                policyDecision.Risk);
            var authorizationDecision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.ActionExecute,
                target);
            if (authorizationDecision.Decision
                == AuthorizationDecisionKind.Deny)
            {
                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "actions.execute",
                    AgentAccessCapability.ActionExecute,
                    AuthorizationAuditOutcome.Denied,
                    authorizationDecision.ReasonCode,
                    target);
                return SecureAuthorization.Denied(authorizationDecision);
            }

            if (policyDecision.Decision == UiPolicyDecisionKind.Deny)
            {
                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "actions.execute",
                    AgentAccessCapability.ActionExecute,
                    AuthorizationAuditOutcome.Denied,
                    "UI_POLICY_DENIED",
                    target,
                    errorCode: "UI_POLICY_DENIED");
                return Results.Json(new
                {
                    policy = policyDecision,
                    errorCode = "UI_POLICY_DENIED",
                    error = policyDecision.Reason
                }, statusCode: StatusCodes.Status403Forbidden);
            }

            if (policyDecision.Decision
                == UiPolicyDecisionKind.RequireConfirmation)
            {
                return Results.Json(new
                {
                    policy = policyDecision,
                    errorCode = "CALLER_CONFIRMATION_REQUIRED",
                    error = policyDecision.Reason
                }, statusCode: StatusCodes.Status409Conflict);
            }

            var approvalRequired = authorizationDecision.Decision
                == AuthorizationDecisionKind.RequireApproval;
            if (approvalRequired
                && string.IsNullOrWhiteSpace(envelope.ApprovalId))
            {
                AgentAccessApprovalRecord approval;
                try
                {
                    approval = approvals.CreateOrGetPending(
                        principal.ClientId,
                        AgentAccessCapability.ActionExecute,
                        requestDigest,
                        new ApprovalDisplayTarget(
                            target.ProcessName,
                            target.WindowTitle,
                            actionContext.Element.Name,
                            target.Role,
                            target.AutomationId,
                            target.Action,
                            target.Risk),
                        DateTimeOffset.UtcNow);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Json(new
                    {
                        errorCode = "APPROVAL_CAPACITY_EXHAUSTED",
                        error = ex.Message
                    }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "actions.execute",
                    AgentAccessCapability.ActionExecute,
                    AuthorizationAuditOutcome.ApprovalRequired,
                    "OPERATOR_APPROVAL_REQUIRED",
                    target);
                return Results.Json(new
                {
                    authorization = authorizationDecision,
                    approval,
                    errorCode = "OPERATOR_APPROVAL_REQUIRED",
                    error = "An operator must approve this exact action request."
                }, statusCode: StatusCodes.Status202Accepted);
            }

            var idempotencyStarted = false;
            if (idempotencyKey is not null
                || approvalRequired
                || policyDecision.Risk
                    is UiActionRisk.Mutating or UiActionRisk.Sensitive)
            {
                if (idempotencyKey is null)
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "IDEMPOTENCY_KEY_REQUIRED",
                        error = "Approved, mutating, and sensitive actions require Idempotency-Key."
                    });
                }

                IdempotencyBeginResult begin;
                try
                {
                    begin = idempotency.Begin(
                        principal.ClientId,
                        idempotencyKey,
                        requestDigest,
                        DateTimeOffset.UtcNow);
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "INVALID_IDEMPOTENCY_KEY",
                        error = ex.Message
                    });
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Json(new
                    {
                        errorCode = "IDEMPOTENCY_CAPACITY_EXHAUSTED",
                        error = ex.Message
                    }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                if (begin.Status == IdempotencyBeginStatus.Replay)
                {
                    SecureAuthorization.Audit(
                        audit,
                        principal,
                        "actions.execute",
                        AgentAccessCapability.ActionExecute,
                        AuthorizationAuditOutcome.Replayed,
                        "IDEMPOTENT_REPLAY",
                        target,
                        idempotencyKey: idempotencyKey);
                    return Results.Content(
                        begin.ResponseJson!,
                        "application/json",
                        Encoding.UTF8,
                        begin.StatusCode);
                }

                if (begin.Status == IdempotencyBeginStatus.Conflict)
                {
                    return Results.Json(new
                    {
                        errorCode = "IDEMPOTENCY_CONFLICT",
                        error = "The key was already used for a different request."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                if (begin.Status == IdempotencyBeginStatus.InProgress)
                {
                    return Results.Json(new
                    {
                        errorCode = "IDEMPOTENCY_IN_PROGRESS",
                        error = "The same request is already executing."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                idempotencyStarted = true;
            }

            if (approvalRequired)
            {
                if (!approvals.ConsumeApproved(
                    envelope.ApprovalId!,
                    principal.ClientId,
                    requestDigest,
                    DateTimeOffset.UtcNow))
                {
                    if (idempotencyStarted && idempotencyKey is not null)
                    {
                        idempotency.Abandon(
                            principal.ClientId,
                            idempotencyKey,
                            requestDigest);
                    }

                    return Results.Json(new
                    {
                        authorization = authorizationDecision,
                        errorCode = "APPROVAL_INVALID",
                        error = "Approval is missing, expired, denied, consumed, self-decided, or bound to another request."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                authorizationDecision = authorizationDecision with
                {
                    Decision = AuthorizationDecisionKind.Allow,
                    ReasonCode = "APPROVAL_CONSUMED",
                    Reason = "A separate operator approved this exact request."
                };
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                UiActionResult result;
                try
                {
                    result = UiActionResultSafety.Redact(await broker.ExecuteAsync(
                        envelope.Action,
                        cancellationToken));
                }
                finally
                {
                    registryState.Invalidate();
                }

                UiSnapshot? postSnapshot = null;
                UiSnapshotDiff? diff = null;
                string? verificationErrorCode = null;
                string? verificationMessage = null;
                try
                {
                    if (result.ErrorCode is "FOREGROUND_CHANGED" or "ACTION_OUTCOME_UNKNOWN")
                    {
                        throw new InvalidOperationException("Action authority revoked.");
                    }
                    if (runtime.ActionSettleDelayMs > 0)
                    {
                        await Task.Delay(
                            runtime.ActionSettleDelayMs,
                            cancellationToken);
                    }

                    var capturedSnapshot = await source.CaptureWindowAsync(
                        actionContext.Snapshot.Window.NativeWindowHandle,
                        cancellationToken);
                    var admission =
                        ProviderSnapshotAdmission.TryCommitExpectedWindow(
                            capturedSnapshot,
                            actionContext.Snapshot.Window.NativeWindowHandle,
                            actionContext.Snapshot.Window.ProcessId,
                            store,
                            registryState);
                    if (admission.Status
                        == ProviderSnapshotAdmissionStatus.TargetMismatch)
                    {
                        verificationErrorCode = "POST_ACTION_TARGET_CHANGED";
                        verificationMessage =
                            "The verification provider returned a different window than the action target.";
                    }
                    else
                    {
                        postSnapshot = capturedSnapshot;
                        diff = admission.Diff;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    verificationErrorCode = "POST_ACTION_CAPTURE_FAILED";
                    verificationMessage =
                        "The action attempt completed, but verification capture failed.";
                }

                var postcondition =
                    UiActionPostconditionEvaluator.Evaluate(
                        envelope.Postcondition,
                        postSnapshot,
                        actionContext.Element);
                var succeeded = result.Succeeded
                    && verificationErrorCode is null
                    && postcondition.Satisfied;
                // The secure action endpoint never returns the full verification
                // snapshot or diff. A scoped ActionExecute grant must not become
                // an implicit SnapshotRead grant. Clients may capture/read again
                // through separately authorized snapshot endpoints.
                var response = new SecureUiActionResponse(
                    authorizationDecision,
                    policyDecision,
                    result,
                    null,
                    null,
                    postcondition,
                    verificationErrorCode,
                    verificationMessage);
                var statusCode = succeeded
                    ? StatusCodes.Status200OK
                    : StatusCodes.Status422UnprocessableEntity;
                var responseJson = JsonSerializer.Serialize(
                    response,
                    WireJson);
                if (idempotencyStarted && idempotencyKey is not null)
                {
                    idempotency.Complete(
                        principal.ClientId,
                        idempotencyKey,
                        requestDigest,
                        responseJson,
                        statusCode,
                        DateTimeOffset.UtcNow);
                }

                stopwatch.Stop();
                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "actions.execute",
                    AgentAccessCapability.ActionExecute,
                    succeeded
                        ? AuthorizationAuditOutcome.Succeeded
                        : AuthorizationAuditOutcome.Failed,
                    succeeded ? "ACTION_VERIFIED" : "ACTION_NOT_VERIFIED",
                    target,
                    result.ErrorCode ?? verificationErrorCode
                        ?? postcondition.ErrorCode,
                    stopwatch.Elapsed.TotalMilliseconds,
                    idempotencyKey);
                return Results.Content(
                    responseJson,
                    "application/json",
                    Encoding.UTF8,
                    statusCode);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                var failureJson = JsonSerializer.Serialize(new
                {
                    authorization = authorizationDecision,
                    policy = policyDecision,
                    errorCode = "ACTION_OUTCOME_UNKNOWN",
                    error = "The action outcome could not be safely determined. Do not retry with a different idempotency key.",
                    schemaVersion = AgentAccessAuthorizationVersion.Schema
                }, WireJson);
                if (idempotencyStarted && idempotencyKey is not null)
                {
                    idempotency.Complete(
                        principal.ClientId,
                        idempotencyKey,
                        requestDigest,
                        failureJson,
                        StatusCodes.Status500InternalServerError,
                        DateTimeOffset.UtcNow);
                }

                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "actions.execute",
                    AgentAccessCapability.ActionExecute,
                    AuthorizationAuditOutcome.Failed,
                    "ACTION_OUTCOME_UNKNOWN",
                    target,
                    errorCode: ex is OperationCanceledException
                        ? "ACTION_CANCELED"
                        : "ACTION_OUTCOME_UNKNOWN",
                    durationMs: stopwatch.Elapsed.TotalMilliseconds,
                    idempotencyKey: idempotencyKey);
                return Results.Content(
                    failureJson,
                    "application/json",
                    Encoding.UTF8,
                    StatusCodes.Status500InternalServerError);
            }
        }
        finally
        {
            operationGate.Release();
        }
    }

    private static UiActionContext BuildActionContext(
        SecureApiRuntimeOptions runtime,
        UiActionRequest request,
        IUiStateStore store,
        UiaElementRegistry registry)
    {
        var snapshot = store.Get(request.SnapshotId);
        var element = snapshot?.Find(request.ElementId);
        return new UiActionContext(
            runtime.ActionsEnabled,
            request,
            snapshot,
            element,
            registry.CurrentSnapshotId);
    }

    private static async Task<UiWindowCandidate?> FindWindowAsync(
        IUiWindowSource source,
        long handle,
        CancellationToken cancellationToken)
    {
        var windows = await source.ListWindowsAsync(cancellationToken);
        return windows.FirstOrDefault(window =>
            window.NativeWindowHandle == handle);
    }

    private static bool TryReadNonNegativeLong(
        IQueryCollection query,
        string name,
        long fallback,
        out long value)
    {
        value = fallback;
        if (!query.TryGetValue(name, out var values))
        {
            return true;
        }

        return values.Count == 1
            && !string.IsNullOrEmpty(values[0])
            && values[0]!.All(character =>
                character is >= '0' and <= '9')
            && long.TryParse(
                values[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value);
    }

    private static bool TryReadPositiveInt(
        IQueryCollection query,
        string name,
        int fallback,
        int minimum,
        int maximum,
        out int value)
    {
        value = fallback;
        if (!query.TryGetValue(name, out var values))
        {
            return true;
        }

        return values.Count == 1
            && !string.IsNullOrEmpty(values[0])
            && values[0]!.All(character =>
                character is >= '0' and <= '9')
            && int.TryParse(
                values[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value)
            && value >= minimum
            && value <= maximum;
    }

    private static string? ReadSingleHeader(
        HttpRequest request,
        string name)
    {
        if (!request.Headers.TryGetValue(name, out var values)
            || values.Count != 1
            || string.IsNullOrWhiteSpace(values[0]))
        {
            return null;
        }

        return values[0];
    }
}
