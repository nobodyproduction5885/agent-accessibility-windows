using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Windows;

namespace AgentAccess.Provider.Worker;

internal sealed partial class ProviderWorkerHost
{
    private bool _actionAuthorityFaulted;

    private void ThrowIfActionAuthorityFaulted()
    {
        if (_actionAuthorityFaulted)
        {
            throw new ProviderProtocolException("PROVIDER_ACTION_AUTHORITY_REVOKED",
                "The worker action authority has been revoked.");
        }
    }

    private async Task<ProviderEnvelope> DispatchAsync(
        ProviderEnvelope envelope,
        CancellationToken cancellationToken)
    {
        return envelope.Operation switch
        {
            ProviderOperation.Ping => Respond(
                envelope,
                new ProviderPingResponse(
                    DateTimeOffset.UtcNow,
                    Environment.ProcessId,
                    _options.Generation,
                    _observations.Count)),
            ProviderOperation.ListWindows => await ListWindowsAsync(
                envelope,
                cancellationToken).ConfigureAwait(false),
            ProviderOperation.CaptureActiveWindow => await CaptureAsync(
                envelope,
                active: true,
                observation: false,
                cancellationToken).ConfigureAwait(false),
            ProviderOperation.CaptureWindow => await CaptureAsync(
                envelope,
                active: false,
                observation: false,
                cancellationToken).ConfigureAwait(false),
            ProviderOperation.CaptureObservationWindow => await CaptureAsync(
                envelope,
                active: false,
                observation: true,
                cancellationToken).ConfigureAwait(false),
            ProviderOperation.ExecuteAction => await ExecuteActionAsync(
                envelope,
                cancellationToken).ConfigureAwait(false),
            ProviderOperation.StartObservation => await StartObservationAsync(
                envelope,
                cancellationToken).ConfigureAwait(false),
            ProviderOperation.StopObservation => await StopObservationAsync(
                envelope,
                cancellationToken).ConfigureAwait(false),
            ProviderOperation.IsWindowAlive => WindowAlive(envelope),
            ProviderOperation.Shutdown => Respond(
                envelope,
                new ProviderShutdownResponse(true)),
            _ => throw new ProviderProtocolException(
                "PROVIDER_OPERATION_UNSUPPORTED",
                $"Unsupported provider operation '{envelope.Operation}'.")
        };
    }

    private async Task<ProviderEnvelope> ListWindowsAsync(
        ProviderEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var source = CreateSource(new ProviderCaptureRequest(
            null,
            PublishActionRegistry: false,
            ProviderProtocolConstants.DefaultCaptureMaxDepth,
            ProviderProtocolConstants.DefaultCaptureMaxElements,
            ProviderProtocolConstants.DefaultCaptureMaxValueLength));
        var windows = await source.ListWindowsAsync(cancellationToken)
            .ConfigureAwait(false);
        return Respond(
            envelope,
            new ProviderListWindowsResponse(windows));
    }

    private async Task<ProviderEnvelope> CaptureAsync(
        ProviderEnvelope envelope,
        bool active,
        bool observation,
        CancellationToken cancellationToken)
    {
        var request = ProviderJson.ReadPayload<ProviderCaptureRequest>(
            envelope);
        ProviderProtocolValidator.ValidateCaptureMode(
            envelope.Operation,
            request.PublishActionRegistry);
        ValidateCaptureRequest(request, active, observation);
        if (!observation)
        {
            ThrowIfActionAuthorityFaulted();
            // A new action-capable capture replaces the prior registry. Clear
            // its capability before any UIA work so capture failure cannot
            // leave an older token usable against partially replaced state.
            Interlocked.Exchange(ref _registryToken, null);
        }

        var source = CreateSource(request);
        var stopwatch = Stopwatch.StartNew();
        UiSnapshot snapshot;
        if (active)
        {
            snapshot = await source.CaptureActiveWindowAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        else if (observation)
        {
            snapshot = await source.CaptureObservationWindowAsync(
                request.NativeWindowHandle!.Value,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            snapshot = await source.CaptureWindowAsync(
                request.NativeWindowHandle!.Value,
                cancellationToken).ConfigureAwait(false);
        }

        stopwatch.Stop();
        string? registryToken = null;
        if (request.PublishActionRegistry && !observation)
        {
            registryToken = CreateRegistryToken();
            Interlocked.Exchange(ref _registryToken, registryToken);
        }

        return Respond(
            envelope,
            new ProviderCaptureResponse(
                snapshot,
                _options.Generation,
                registryToken,
                new ProviderCaptureDiagnostics(
                    stopwatch.Elapsed.TotalMilliseconds,
                    snapshot.Elements.Count,
                    snapshot.Truncated)));
    }

    private async Task<ProviderEnvelope> ExecuteActionAsync(
        ProviderEnvelope envelope,
        CancellationToken cancellationToken)
    {
        try
        {
            ThrowIfActionAuthorityFaulted();
            var request = ProviderJson.ReadPayload<ProviderExecuteActionRequest>(
                envelope);
            if (request.Action is null)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_ACTION_REQUEST_INVALID",
                    "The provider action request is incomplete.");
            }

            if (request.Generation != _options.Generation
                || !TokenMatches(request.RegistryToken, _registryToken)
                || !string.Equals(
                    request.Action.SnapshotId,
                    _registry.CurrentSnapshotId,
                    StringComparison.Ordinal))
            {
                throw new ProviderProtocolException(
                    "PROVIDER_REGISTRY_STALE",
                    "The action registry is stale or belongs to another worker generation.");
            }

            UiActionResult result;
            if (request.Action.Action == UiActionKind.Focus)
            {
                Interlocked.Exchange(ref _registryToken, null);
                result = await _broker.ExecuteFocusAsync(request.Action, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                result = await ExecuteNativeActionAsync(request, envelope.RequestId, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (result.ErrorCode is "FOREGROUND_CHANGED" or "ACTION_OUTCOME_UNKNOWN")
            {
                _actionAuthorityFaulted = true;
            }

            return Respond(
                envelope,
                new ProviderExecuteActionResponse(
                    result,
                    RegistryInvalidated: true,
                    _options.Generation));
        }
        finally
        {
            _registry.Invalidate();
            Interlocked.Exchange(ref _registryToken, null);
        }
    }

    private async Task<UiActionResult> ExecuteNativeActionAsync(
        ProviderExecuteActionRequest request, string requestId, CancellationToken cancellationToken)
    {
        UiActionResult result;
        try
        {
            using var safety = new ActionWorkerSafetyMonitor();
            var prepared = await _broker.PrepareNativeAsync(request.Action, cancellationToken)
                .ConfigureAwait(false);
            // Derive the exact immutable binding before consuming authority;
            // consume it before any child launch or possible Execute write.
            Interlocked.Exchange(ref _registryToken, null);
            _registry.Invalidate();
            result = prepared.Failure ?? await _actionWorker.ExecuteAsync(
                request.Action, prepared.Binding!, _options.Generation,
                requestId, request.RegistryToken, safety, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ForegroundSafetyException)
        {
            result = UiaActionBroker.Fail(request.Action, "FOREGROUND_CHANGED",
                "Foreground safety failed across the isolated action boundary.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            result = UiaActionBroker.Fail(request.Action, "ACTION_OUTCOME_UNKNOWN",
                "The action boundary could not verify completion. Do not redispatch.");
        }
        return result;
    }

    private async Task<ProviderEnvelope> StartObservationAsync(
        ProviderEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var request = ProviderJson.ReadPayload<
            ProviderStartObservationRequest>(envelope);
        ProviderProtocolValidator.ValidateRequestId(request.SessionId);
        if (request.NativeWindowHandle <= 0)
        {
            throw new ProviderProtocolException(
                "PROVIDER_WINDOW_HANDLE_INVALID",
                "Observation requires a positive window handle.");
        }

        if (_observations.Count
            >= ProviderProtocolConstants.MaximumObservationSessions)
        {
            throw new ProviderProtocolException(
                "PROVIDER_OBSERVATION_CAPACITY",
                "The bounded provider observation capacity is exhausted.");
        }

        var source = new UiaObservationSignalSource(_executor);
        if (!_observations.TryAdd(request.SessionId, source))
        {
            await source.DisposeAsync().ConfigureAwait(false);
            throw new ProviderProtocolException(
                "PROVIDER_OBSERVATION_DUPLICATE",
                "The provider observation session already exists.");
        }

        if (!_eventQueue.TryRegisterSession(request.SessionId))
        {
            _observations.TryRemove(request.SessionId, out _);
            await source.DisposeAsync().ConfigureAwait(false);
            throw new ProviderProtocolException(
                "PROVIDER_OBSERVATION_CAPACITY",
                "The bounded provider observation event capacity is exhausted.");
        }

        try
        {
            await source.StartAsync(
                request.NativeWindowHandle,
                signal =>
                {
                    QueueObservationSignal(
                        request.SessionId,
                        source,
                        signal);
                    return ValueTask.CompletedTask;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _observations.TryRemove(request.SessionId, out _);
            await source.DisposeAsync().ConfigureAwait(false);
            _eventQueue.RemoveSession(request.SessionId);
            throw;
        }

        return Respond(
            envelope,
            new ProviderObservationResponse(
                request.SessionId,
                Accepted: true));
    }

    private async Task<ProviderEnvelope> StopObservationAsync(
        ProviderEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var request = ProviderJson.ReadPayload<
            ProviderStopObservationRequest>(envelope);
        ProviderProtocolValidator.ValidateRequestId(request.SessionId);
        var accepted = _observations.TryRemove(
            request.SessionId,
            out var source);
        if (source is not null)
        {
            try
            {
                await source.StopAsync(cancellationToken).ConfigureAwait(false);
                await source.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _eventQueue.RemoveSession(request.SessionId);
            }
        }
        else
        {
            _eventQueue.RemoveSession(request.SessionId);
        }

        return Respond(
            envelope,
            new ProviderObservationResponse(
                request.SessionId,
                accepted));
    }

    private ProviderEnvelope WindowAlive(ProviderEnvelope envelope)
    {
        var request = ProviderJson.ReadPayload<ProviderWindowAliveRequest>(
            envelope);
        return Respond(
            envelope,
            new ProviderWindowAliveResponse(
                request.NativeWindowHandle,
                _windowProbe.IsWindowAlive(request.NativeWindowHandle)));
    }

    private void QueueObservationSignal(
        string sessionId,
        UiaObservationSignalSource source,
        UiObservationSignal signal)
    {
        if (!_observations.TryGetValue(sessionId, out var active)
            || !ReferenceEquals(active, source))
        {
            return;
        }

        var payload = new ProviderObservationSignalEvent(
            sessionId,
            signal);
        var item = ProviderEnvelope.Create(
            ProviderMessageKind.Event,
            ProviderRequestId.New(),
            _options.Generation,
            ProviderOperation.StartObservation,
            payload);
        if (!_eventQueue.TryEnqueue(item, payload))
        {
            if (_eventQueue.IsTerminalSession(sessionId))
            {
                return;
            }

            if (!_observations.TryGetValue(sessionId, out active)
                || !ReferenceEquals(active, source))
            {
                return;
            }

            // A terminal WindowClosed signal is never silently dropped. If
            // its reserved queue is exhausted, fail the generation so every
            // affected host session receives ProviderGenerationLost.
            _lifetime.Cancel();
        }
    }

    private ProviderEnvelope Respond<T>(
        ProviderEnvelope request,
        T payload) =>
        ProviderEnvelope.Create(
            ProviderMessageKind.Response,
            request.RequestId,
            _options.Generation,
            request.Operation,
            payload);

    private static void ValidateCaptureRequest(
        ProviderCaptureRequest request,
        bool active,
        bool observation)
    {
        if (!active && request.NativeWindowHandle is not > 0)
        {
            throw new ProviderProtocolException(
                "PROVIDER_WINDOW_HANDLE_REQUIRED",
                "Exact-window capture requires a positive native handle.");
        }

        if (active && request.NativeWindowHandle is not null)
        {
            throw new ProviderProtocolException(
                "PROVIDER_ACTIVE_TARGET_INVALID",
                "Active-window capture must not include a native handle.");
        }

        if (request.MaxDepth is < ProviderProtocolConstants.MinimumCaptureMaxDepth
                or > ProviderProtocolConstants.MaximumCaptureMaxDepth
            || request.MaxElements is < ProviderProtocolConstants.MinimumCaptureMaxElements
                or > ProviderProtocolConstants.MaximumCaptureMaxElements
            || request.MaxValueLength is < ProviderProtocolConstants.MinimumCaptureMaxValueLength
                or > ProviderProtocolConstants.MaximumCaptureMaxValueLength)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_BOUNDS_INVALID",
                "Provider capture bounds are outside the supported limits.");
        }
    }

    private static string CreateRegistryToken()
    {
        Span<byte> value = stackalloc byte[32];
        RandomNumberGenerator.Fill(value);
        return Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static bool TokenMatches(string provided, string? expected)
    {
        if (string.IsNullOrWhiteSpace(provided)
            || string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        var left = Encoding.UTF8.GetBytes(provided);
        var right = Encoding.UTF8.GetBytes(expected);
        return left.Length == right.Length
            && CryptographicOperations.FixedTimeEquals(left, right);
    }
}
