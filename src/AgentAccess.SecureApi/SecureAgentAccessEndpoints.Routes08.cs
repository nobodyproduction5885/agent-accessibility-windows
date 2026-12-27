using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentAccess.Api;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Policy;
using AgentAccess.State;

namespace AgentAccess.SecureApi;

internal static partial class SecureAgentAccessEndpoints
{
    private static void MapSnapshotsByHandle(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/snapshots/window/{handle:long}", async (
            HttpContext context,
            long handle,
            IUiWindowSource source,
            IUiStateStore store,
            IUiActionRegistryState registry,
            SecureApiOperationGate operationGate,
            AgentAccessAuthorizationService authorization,
            AuthorizationAuditJournal audit,
            CancellationToken cancellationToken) =>
        {
            var candidate = await FindWindowAsync(
                source,
                handle,
                cancellationToken);
            if (candidate is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "WINDOW_NOT_FOUND",
                    error = "Window was not found."
                });
            }

            var target = SecureAuthorization.WindowTarget(candidate);
            var decision = SecureAuthorization.Evaluate(
                context,
                authorization,
                AgentAccessCapability.SnapshotCapture,
                target);
            if (!decision.Allowed)
            {
                return SecureAuthorization.Denied(decision);
            }

            var principal = SecureApiContext.Principal(context);
            var stopwatch = Stopwatch.StartNew();
            await operationGate.WaitAsync(cancellationToken);
            try
            {
                var snapshot = await source.CaptureWindowAsync(
                    handle,
                    cancellationToken);
                AgentAccessAuthorizationDecision? capturedDecision = null;
                AgentAccessTarget? capturedTarget = null;
                var admission =
                    ProviderSnapshotAdmission.TryCommitExpectedWindow(
                        snapshot,
                        handle,
                        candidate.ProcessId,
                        store,
                        registry,
                        capturedSnapshot =>
                        {
                            capturedTarget =
                                SecureAuthorization.SnapshotTarget(
                                    capturedSnapshot);
                            capturedDecision = SecureAuthorization.Evaluate(
                                context,
                                authorization,
                                AgentAccessCapability.SnapshotCapture,
                                capturedTarget);
                            return capturedDecision.Allowed;
                        });
                if (admission.Status
                    == ProviderSnapshotAdmissionStatus.TargetMismatch)
                {
                    return Results.Json(new
                    {
                        errorCode = "CAPTURE_TARGET_CHANGED",
                        error = "The provider returned a different window than the authorized target."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                if (admission.Status
                    == ProviderSnapshotAdmissionStatus.Rejected)
                {
                    SecureAuthorization.Audit(
                        audit,
                        principal,
                        "snapshots.capture",
                        AgentAccessCapability.SnapshotCapture,
                        AuthorizationAuditOutcome.Denied,
                        "CAPTURE_TARGET_CHANGED",
                        capturedTarget!);
                    return SecureAuthorization.Denied(capturedDecision!);
                }

                stopwatch.Stop();
                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "snapshots.capture",
                    AgentAccessCapability.SnapshotCapture,
                    AuthorizationAuditOutcome.Succeeded,
                    "SNAPSHOT_CAPTURED",
                    capturedTarget!,
                    durationMs: stopwatch.Elapsed.TotalMilliseconds);
                return Results.Ok(new
                {
                    snapshot,
                    diff = admission.Diff
                });
            }
            finally
            {
                operationGate.Release();
            }
        });
    }

    private static void MapSnapshotsMatch(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/snapshots/match", async (
            HttpContext context,
            string? title,
            string? process,
            IUiWindowSource source,
            IUiStateStore store,
            IUiActionRegistryState registry,
            SecureApiOperationGate operationGate,
            AgentAccessAuthorizationService authorization,
            AuthorizationAuditJournal audit,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(title)
                && string.IsNullOrWhiteSpace(process))
            {
                return Results.BadRequest(new
                {
                    errorCode = "SELECTOR_REQUIRED",
                    error = "Provide title and/or process."
                });
            }

            var windows = await source.ListWindowsAsync(cancellationToken);
            var matches = UiWindowSelector.Match(windows, title, process)
                .Where(window => SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.SnapshotCapture,
                    SecureAuthorization.WindowTarget(window)).Allowed)
                .ToArray();
            if (matches.Length == 0)
            {
                return Results.NotFound(new
                {
                    errorCode = "WINDOW_NOT_FOUND",
                    error = "No authorized top-level window matched."
                });
            }

            if (matches.Length > 1)
            {
                return Results.Json(new
                {
                    errorCode = "AMBIGUOUS_WINDOW_SELECTOR",
                    error = "More than one authorized window matched. Use a native handle.",
                    candidates = matches.Take(25).ToArray()
                }, statusCode: StatusCodes.Status409Conflict);
            }

            var principal = SecureApiContext.Principal(context);
            var target = SecureAuthorization.WindowTarget(matches[0]);
            await operationGate.WaitAsync(cancellationToken);
            try
            {
                var snapshot = await source.CaptureWindowAsync(
                    matches[0].NativeWindowHandle,
                    cancellationToken);
                AgentAccessAuthorizationDecision? capturedDecision = null;
                AgentAccessTarget? capturedTarget = null;
                var admission =
                    ProviderSnapshotAdmission.TryCommitExpectedWindow(
                        snapshot,
                        matches[0].NativeWindowHandle,
                        matches[0].ProcessId,
                        store,
                        registry,
                        capturedSnapshot =>
                        {
                            capturedTarget =
                                SecureAuthorization.SnapshotTarget(
                                    capturedSnapshot);
                            capturedDecision = SecureAuthorization.Evaluate(
                                context,
                                authorization,
                                AgentAccessCapability.SnapshotCapture,
                                capturedTarget);
                            return capturedDecision.Allowed;
                        });
                if (admission.Status
                    == ProviderSnapshotAdmissionStatus.TargetMismatch)
                {
                    return Results.Json(new
                    {
                        errorCode = "CAPTURE_TARGET_CHANGED",
                        error = "The provider returned a different window than the authorized target."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                if (admission.Status
                    == ProviderSnapshotAdmissionStatus.Rejected)
                {
                    SecureAuthorization.Audit(
                        audit,
                        principal,
                        "snapshots.capture.match",
                        AgentAccessCapability.SnapshotCapture,
                        AuthorizationAuditOutcome.Denied,
                        "CAPTURE_TARGET_CHANGED",
                        capturedTarget!);
                    return SecureAuthorization.Denied(capturedDecision!);
                }

                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "snapshots.capture.match",
                    AgentAccessCapability.SnapshotCapture,
                    AuthorizationAuditOutcome.Succeeded,
                    "SNAPSHOT_CAPTURED",
                    capturedTarget!);
                return Results.Ok(new
                {
                    snapshot,
                    diff = admission.Diff,
                    matchedWindow = matches[0]
                });
            }
            finally
            {
                operationGate.Release();
            }
        });
    }

}
