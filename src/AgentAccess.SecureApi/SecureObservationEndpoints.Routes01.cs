using System.Globalization;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static void MapStart(RouteGroupBuilder group)
    {
        group.MapPost("/", async (
            HttpContext context,
            UiObservationStartRequest request,
            IUiWindowSource windows,
            IUiObservationSnapshotSource snapshots,
            IUiObservationSessionManager manager,
            SecureObservationOwnership ownership,
            SecureApiOperationGate operationGate,
            AgentAccessAuthorizationService authorization,
            AuthorizationAuditJournal audit,
            CancellationToken cancellationToken) =>
        {
            var principal = SecureApiContext.Principal(context);
            await operationGate.WaitAsync(cancellationToken);
            try
            {
                ownership.Prune(manager.List().Select(status => status.SessionId));
                var candidate = (await windows.ListWindowsAsync(cancellationToken))
                    .FirstOrDefault(window =>
                        window.NativeWindowHandle == request.NativeWindowHandle);
                if (candidate is null)
                {
                    return Results.Json(new
                    {
                        errorCode = "WINDOW_UNAVAILABLE",
                        error = "The requested window is unavailable."
                    }, statusCode: StatusCodes.Status410Gone);
                }

                var target = SecureAuthorization.WindowTarget(candidate);
                var decision = SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.ObservationManage,
                    target);
                if (!decision.Allowed)
                {
                    return SecureAuthorization.Denied(decision);
                }

                var preflight = await snapshots.CaptureObservationWindowAsync(
                    request.NativeWindowHandle,
                    new UiCaptureBounds(
                        request.MaxDepth,
                        request.MaxElements,
                        request.MaxValueLength),
                    cancellationToken);
                if (!SecureApiValidation.IsExpectedWindow(
                    preflight,
                    request.NativeWindowHandle,
                    candidate.ProcessId))
                {
                    return Results.Json(new
                    {
                        errorCode = "OBSERVATION_TARGET_CHANGED",
                        error = "The provider returned a different window than the authorized target."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                var capturedTarget = SecureAuthorization.SnapshotTarget(preflight);
                var capturedDecision = SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.ObservationManage,
                    capturedTarget);
                if (!capturedDecision.Allowed)
                {
                    return SecureAuthorization.Denied(capturedDecision);
                }

                var status = await manager.StartAsync(
                    request,
                    cancellationToken);
                var initialSnapshot = manager.GetLatestSnapshot(status.SessionId);
                if (initialSnapshot is null
                    || !SecureApiValidation.IsExpectedWindow(
                        initialSnapshot,
                        request.NativeWindowHandle,
                        candidate.ProcessId))
                {
                    await manager.StopAsync(status.SessionId, CancellationToken.None);
                    return Results.Json(new
                    {
                        errorCode = "OBSERVATION_TARGET_CHANGED",
                        error = "The observation could not establish the exact authorized target."
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                var initialTarget = SecureAuthorization.SnapshotTarget(initialSnapshot);
                var initialDecision = SecureAuthorization.Evaluate(
                    context,
                    authorization,
                    AgentAccessCapability.ObservationManage,
                    initialTarget);
                if (!initialDecision.Allowed)
                {
                    await manager.StopAsync(status.SessionId, CancellationToken.None);
                    return SecureAuthorization.Denied(initialDecision);
                }

                ownership.Bind(
                    status.SessionId,
                    principal.ClientId,
                    initialTarget,
                    candidate.ProcessId);
                SecureAuthorization.Audit(
                    audit,
                    principal,
                    "observations.start",
                    AgentAccessCapability.ObservationManage,
                    AuthorizationAuditOutcome.Succeeded,
                    "OBSERVATION_STARTED",
                    initialTarget);
                return Results.Created(
                    $"/v1/observations/{status.SessionId}",
                    status);
            }
            catch (UiObservationValidationException ex)
            {
                return Results.BadRequest(new
                {
                    errorCode = ex.ErrorCode,
                    error = ex.Message
                });
            }
            catch (UiObservationConflictException ex)
            {
                return Results.Json(new
                {
                    errorCode = ex.ErrorCode,
                    error = ex.Message
                }, statusCode: StatusCodes.Status409Conflict);
            }
            catch (UiObservationWindowUnavailableException ex)
            {
                return Results.Json(new
                {
                    errorCode = "WINDOW_UNAVAILABLE",
                    error = ex.Message
                }, statusCode: StatusCodes.Status410Gone);
            }
            finally
            {
                operationGate.Release();
            }
        });
    }

    private static void MapList(RouteGroupBuilder group)
    {
        group.MapGet("/", async (
            HttpContext context,
            IUiObservationSessionManager manager,
            IUiWindowSource windows,
            SecureObservationOwnership ownership,
            AgentAccessAuthorizationService authorization,
            CancellationToken cancellationToken) =>
        {
            var retained = manager.List();
            ownership.Prune(retained.Select(status => status.SessionId));
            var currentWindows = (await windows.ListWindowsAsync(cancellationToken))
                .ToDictionary(
                    candidate => candidate.NativeWindowHandle,
                    candidate => candidate);
            var statuses = retained
                .Where(status => CanAccessResolved(
                    context,
                    status,
                    currentWindows.GetValueOrDefault(status.NativeWindowHandle),
                    manager.GetLatestSnapshot(status.SessionId),
                    ownership,
                    authorization))
                .ToArray();
            return Results.Ok(statuses);
        });
    }

}
