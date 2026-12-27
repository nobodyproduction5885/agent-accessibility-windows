using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using AgentAccess.Core;
using AgentAccess.Provider.Client;
using AgentAccess.Provider.Protocol;
using AgentAccess.Windows;

namespace AgentAccess.Provider.Supervisor;

public sealed class ProviderSupervisor :
    IUiWindowSource,
    IUiObservationSnapshotSource,
    IUiObservationSignalSourceFactory,
    IUiObservationWindowProbe,
    IUiActionBroker,
    IUiActionRegistryState,
    IProviderHealthSource,
    IProviderSnapshotMetadataSource,
    IAsyncDisposable
{
    private const int MaximumSeenSnapshotIds = 100_000;
    private readonly object _stateGate = new();
    private readonly ProviderSupervisorOptions _options;
    private readonly IProviderPackageIdentityVerifier _packageIdentityVerifier;
    private readonly IUiActionRegistryPublisher? _registryMirror;
    private readonly ProviderRestartBudget _restartBudget;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _requestGate = new(4, 4);
    private readonly SemaphoreSlim _registryGate = new(1, 1);
    private readonly SemaphoreSlim _observationCapacity = new(
        ProviderProtocolConstants.MaximumObservationSessions,
        ProviderProtocolConstants.MaximumObservationSessions);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<string, ProviderSnapshotMetadata>
        _snapshotMetadata = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _seenSnapshotIds =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, UiWindowCandidate>
        _knownWindows = new();
    private readonly ConcurrentDictionary<
        string,
        ObservationSinkRegistration> _observationSinks =
        new(StringComparer.Ordinal);

    private ProviderClient? _client;
    private Process? _worker;
    private KillOnCloseProcessJob? _workerJob;
    private NamedPipeServerStream? _pipe;
    private Task? _heartbeatMonitor;
    private Task? _connectionMonitor;
    private ProviderHealthSnapshot _health;
    private string? _activeRegistrySnapshotId;
    private Task? _readinessTask;
    private Task? _stopTask;
    private long _generation;
    private long _failedGeneration;
    private string? _failedGenerationCode;
    private int _failedGenerationCodePriority;
    private int _failureCodeFrozen;
    private int _activeRequests;
    private int _packageIdentityVerified;
    private int _stopping;
    private int _disposed;
    private int _mutationSafetyFaulted;

    public ProviderSupervisor(
        ProviderSupervisorOptions options,
        IProviderPackageIdentityVerifier? packageIdentityVerifier = null,
        IUiActionRegistryPublisher? registryMirror = null)
    {
        _options = (options
            ?? throw new ArgumentNullException(nameof(options))).Validate();
        _packageIdentityVerifier = packageIdentityVerifier
            ?? new ProviderFilePackageIdentityVerifier();
        _registryMirror = registryMirror;
        _restartBudget = new ProviderRestartBudget(
            _options.MaximumRestarts,
            _options.RestartWindow,
            _options.MinimumRestartBackoff,
            _options.MaximumRestartBackoff);
        _health = NewHealth(ProviderSupervisorState.Stopped);
    }

    public ProviderHealthSnapshot Health
    {
        get
        {
            lock (_stateGate)
            {
                return _health with
                {
                    ActiveRequests = Volatile.Read(ref _activeRequests),
                    ActiveObservations = _observationSinks.Count,
                    RestartBudgetRemaining =
                        _restartBudget.Remaining(DateTimeOffset.UtcNow),
                    PackageIdentityVerified =
                        Volatile.Read(ref _packageIdentityVerified) != 0
                };
            }
        }
    }

    public string? CurrentSnapshotId =>
        Volatile.Read(ref _activeRegistrySnapshotId);

    public int Count =>
        CurrentSnapshotId is { } snapshotId
        && _snapshotMetadata.TryGetValue(snapshotId, out var metadata)
            ? metadata.ElementCount
            : 0;

    public bool TryGetSnapshotMetadata(
        string snapshotId,
        out ProviderSnapshotMetadata? metadata)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            metadata = null;
            return false;
        }

        return _snapshotMetadata.TryGetValue(snapshotId, out metadata);
    }

    public async Task<IReadOnlyList<UiWindowCandidate>> ListWindowsAsync(
        CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync<object, ProviderListWindowsResponse>(
            ProviderOperation.ListWindows,
            new { },
            cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                ThrowIfGenerationNotReady(result.Generation);
                var windows = result.Response.Windows;
                if (windows is null
                    || windows.Any(candidate => candidate is null
                        || candidate.NativeWindowHandle <= 0
                        || candidate.ProcessId < 0
                        || candidate.Title is null))
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_WINDOW_LIST_INVALID",
                        "The provider returned an invalid window-list payload.");
                }

                _knownWindows.Clear();
                foreach (var candidate in windows)
                {
                    _knownWindows[candidate.NativeWindowHandle] = candidate;
                }
            }
        }
        catch (ProviderProtocolException ex)
            when (IsWorkerResponseIntegrityFailure(ex.ErrorCode))
        {
            await FailGenerationAsync(
                result.Generation,
                ex.ErrorCode).ConfigureAwait(false);
            throw;
        }

        return result.Response.Windows;
    }

    public Task<UiSnapshot> CaptureActiveWindowAsync(
        CancellationToken cancellationToken = default) =>
        CaptureAsync(
            ProviderOperation.CaptureActiveWindow,
            nativeWindowHandle: null,
            publishActionRegistry: true,
            captureBounds: null,
            cancellationToken);

    public Task<UiSnapshot> CaptureWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default) =>
        CaptureAsync(
            ProviderOperation.CaptureWindow,
            nativeWindowHandle,
            publishActionRegistry: true,
            captureBounds: null,
            cancellationToken);

    public Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default) =>
        CaptureAsync(
            ProviderOperation.CaptureObservationWindow,
            nativeWindowHandle,
            publishActionRegistry: false,
            captureBounds: null,
            cancellationToken);

    public Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        UiCaptureBounds bounds,
        CancellationToken cancellationToken = default) =>
        CaptureAsync(
            ProviderOperation.CaptureObservationWindow,
            nativeWindowHandle,
            publishActionRegistry: false,
            bounds,
            cancellationToken);

    public async Task<UiActionResult> ExecuteAsync(
        UiActionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetime.Token);
        await _registryGate.WaitAsync(linkedCancellation.Token)
            .ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _mutationSafetyFaulted) != 0)
            {
                return new UiActionResult(false, request.SnapshotId, request.ElementId,
                    request.Action, "The provider action authority has been revoked.",
                    "PROVIDER_ACTION_AUTHORITY_REVOKED");
            }
            if (!_snapshotMetadata.TryGetValue(
                    request.SnapshotId,
                    out var metadata)
                || !metadata.ActionCapable
                || metadata.Generation != Health.Generation
                || string.IsNullOrWhiteSpace(metadata.RegistryToken)
                || !string.Equals(
                    CurrentSnapshotId,
                    request.SnapshotId,
                    StringComparison.Ordinal))
            {
                return new UiActionResult(
                    false,
                    request.SnapshotId,
                    request.ElementId,
                    request.Action,
                    "The provider action registry is stale or belongs to another worker generation.",
                    "PROVIDER_GENERATION_STALE");
            }

            try
            {
                var result = await RequestAsync<
                    ProviderExecuteActionRequest,
                    ProviderExecuteActionResponse>(
                    ProviderOperation.ExecuteAction,
                    new ProviderExecuteActionRequest(
                        request,
                        metadata.Generation,
                        metadata.RegistryToken),
                    cancellationToken,
                    requiredGeneration: metadata.Generation,
                    failGenerationOnCancellation: true)
                    .ConfigureAwait(false);
                UiActionResult safeResult;
                lock (_stateGate)
                {
                    ThrowIfGenerationNotReady(result.Generation);
                    var response = result.Response;
                    if (response.Generation != result.Generation)
                    {
                        throw new ProviderProtocolException(
                            "PROVIDER_GENERATION_MISMATCH",
                            "The action response belongs to another worker generation.");
                    }

                    if (response.Result is null
                        || !string.Equals(
                            response.Result.SnapshotId,
                            request.SnapshotId,
                            StringComparison.Ordinal)
                        || !string.Equals(
                            response.Result.ElementId,
                            request.ElementId,
                            StringComparison.Ordinal)
                        || response.Result.Action != request.Action)
                    {
                        throw new ProviderProtocolException(
                            "PROVIDER_ACTION_RESULT_MISMATCH",
                            "The action result did not match the exact requested snapshot, element, and action.");
                    }

                    if (string.IsNullOrWhiteSpace(response.Result.Message)
                        || response.Result.Message.Length
                            > ProviderProtocolConstants.MaximumErrorLength
                        || response.Result.Message.Any(char.IsControl)
                        || (response.Result.ErrorCode is { } errorCode
                            && !ProviderProtocolValidator.IsBoundedCode(
                                errorCode))
                        || (response.Result.Succeeded
                            && response.Result.ErrorCode is not null)
                        || (!response.Result.Succeeded
                            && response.Result.ErrorCode is null))
                    {
                        throw new ProviderProtocolException(
                            "PROVIDER_ACTION_RESULT_INVALID",
                            "The action result contained invalid bounded status fields.");
                    }

                    if (!response.RegistryInvalidated)
                    {
                        throw new ProviderProtocolException(
                            "PROVIDER_REGISTRY_INVALIDATION_MISSING",
                            "The worker did not confirm invalidation of its pre-action registry.");
                    }

                    safeResult = UiActionResultSafety.Redact(response.Result);
                    if (safeResult.ErrorCode is "FOREGROUND_CHANGED" or "ACTION_OUTCOME_UNKNOWN")
                    {
                        Volatile.Write(ref _mutationSafetyFaulted, 1);
                        Invalidate();
                    }
                }
                if (safeResult.ErrorCode is "FOREGROUND_CHANGED" or "ACTION_OUTCOME_UNKNOWN")
                {
                    await FailGenerationAsync(metadata.Generation, safeResult.ErrorCode)
                        .ConfigureAwait(false);
                }
                return safeResult;
            }
            catch (ProviderProtocolException ex)
                when (IsWorkerResponseIntegrityFailure(ex.ErrorCode))
            {
                await FailGenerationAsync(
                    metadata.Generation,
                    ex.ErrorCode).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            Invalidate();
            _registryGate.Release();
        }
    }

    public IUiObservationSignalSource Create() =>
        new ProviderObservationSignalSource(this);

    public bool IsWindowAlive(long nativeWindowHandle)
    {
        var health = Health;
        return nativeWindowHandle > 0
            && health.State is ProviderSupervisorState.Stopped
                or ProviderSupervisorState.Starting
                or ProviderSupervisorState.Ready
                or ProviderSupervisorState.Degraded
                or ProviderSupervisorState.Restarting;
    }

    public void Invalidate()
    {
        var snapshotId = Interlocked.Exchange(
            ref _activeRegistrySnapshotId,
            null);
        MarkSnapshotReadOnly(snapshotId);
        try
        {
            _registryMirror?.Invalidate();
        }
        catch
        {
            // A local mirror cannot prevent fail-closed invalidation.
        }
    }

    internal async Task<long> StartObservationAsync(
        string sessionId,
        long nativeWindowHandle,
        Func<UiObservationSignal, ValueTask> signalSink,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(signalSink);
        if (nativeWindowHandle <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nativeWindowHandle));
        }

        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        using var linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetime.Token);
        await EnsureReadyAsync(linkedCancellation.Token)
            .ConfigureAwait(false);

        if (!_observationCapacity.Wait(0))
        {
            throw new InvalidOperationException(
                "The bounded provider observation capacity is exhausted.");
        }

        long generation;
        try
        {
            lock (_stateGate)
            {
                generation = _generation;
                ThrowIfGenerationNotReady(generation);
                if (!_observationSinks.TryAdd(
                        sessionId,
                        new ObservationSinkRegistration(
                            generation,
                            signalSink)))
                {
                    throw new InvalidOperationException(
                        "The provider observation session already exists.");
                }
            }
        }
        catch
        {
            _observationCapacity.Release();
            throw;
        }

        try
        {
            var result = await RequestAsync<
                ProviderStartObservationRequest,
                ProviderObservationResponse>(
                ProviderOperation.StartObservation,
                new ProviderStartObservationRequest(
                    sessionId,
                    nativeWindowHandle),
                cancellationToken,
                requiredGeneration: generation,
                failGenerationOnCancellation: true)
                .ConfigureAwait(false);
            lock (_stateGate)
            {
                ThrowIfGenerationNotReady(result.Generation);
                if (!result.Response.Accepted)
                {
                    throw new InvalidOperationException(
                        "The provider worker rejected the observation.");
                }
            }

            return result.Generation;
        }
        catch
        {
            RemoveObservationSink(sessionId, generation);
            throw;
        }
    }

    internal async Task StopObservationAsync(
        string sessionId,
        long generation,
        CancellationToken cancellationToken)
    {
        var health = Health;
        if (generation <= 0
            || health.Generation != generation
            || health.State is not ProviderSupervisorState.Ready)
        {
            RemoveObservationSink(sessionId, generation);
            return;
        }

        ProviderRequestResult<ProviderObservationResponse> result;
        try
        {
            result = await RequestAsync<
                ProviderStopObservationRequest,
                ProviderObservationResponse>(
                ProviderOperation.StopObservation,
                new ProviderStopObservationRequest(sessionId),
                cancellationToken,
                requiredGeneration: generation,
                failGenerationOnCancellation: true)
                .ConfigureAwait(false);
        }
        catch when (Health.State is not ProviderSupervisorState.Ready
            || Health.Generation != generation)
        {
            // Worker loss already terminated the provider-side subscription.
            RemoveObservationSink(sessionId, generation);
            return;
        }

        if (!result.Response.Accepted)
        {
            const string failureCode =
                "PROVIDER_OBSERVATION_STOP_REJECTED";
            await FailGenerationAsync(
                generation,
                failureCode).ConfigureAwait(false);
            throw new ProviderProtocolException(
                failureCode,
                "The worker did not confirm teardown of an active provider observation.");
        }

        RemoveObservationSink(sessionId, generation);
    }

    public Task StopAsync(
        CancellationToken cancellationToken = default)
    {
        // Once shutdown begins it is mandatory process cleanup. A caller's
        // cancellation must not strand the private worker or its pipe.
        _ = cancellationToken;
        lock (_stateGate)
        {
            if (_stopTask is not null
                && !_stopTask.IsFaulted
                && !_stopTask.IsCanceled)
            {
                return _stopTask;
            }

            Volatile.Write(ref _stopping, 1);
            _lifetime.Cancel();
            _stopTask = StopCoreAsync();
            return _stopTask;
        }
    }

    private async Task StopCoreAsync()
    {
        await _lifecycleGate.WaitAsync(CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            SetHealth(ProviderSupervisorState.Stopping);
            var generation = Health.Generation;
            var sinks = DetachObservationSinks();
            InvalidateGeneration(generation);
            try
            {
                await StopWorkerCoreAsync(
                    graceful: true,
                    CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                await NotifyGenerationLostAsync(sinks).ConfigureAwait(false);
            }

            SetHealth(ProviderSupervisorState.Stopped);
        }
        catch (ProviderProtocolException ex)
        {
            SetHealth(
                ProviderSupervisorState.Faulted,
                failureCode: ex.ErrorCode);
            throw;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task<UiSnapshot> CaptureAsync(
        ProviderOperation operation,
        long? nativeWindowHandle,
        bool publishActionRegistry,
        UiCaptureBounds? captureBounds,
        CancellationToken cancellationToken)
    {
        if (!publishActionRegistry)
        {
            return await CaptureCoreAsync(
                operation,
                nativeWindowHandle,
                publishActionRegistry,
                captureBounds,
                cancellationToken).ConfigureAwait(false);
        }

        using var linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetime.Token);
        await _registryGate.WaitAsync(linkedCancellation.Token)
            .ConfigureAwait(false);
        try
        {
            return await CaptureCoreAsync(
                operation,
                nativeWindowHandle,
                publishActionRegistry,
                captureBounds,
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The worker may have replaced its action registry before a
            // canceled/failed response became observable to the host.
            Invalidate();
            throw;
        }
        finally
        {
            _registryGate.Release();
        }
    }

    private async Task<UiSnapshot> CaptureCoreAsync(
        ProviderOperation operation,
        long? nativeWindowHandle,
        bool publishActionRegistry,
        UiCaptureBounds? captureBounds,
        CancellationToken cancellationToken)
    {
        if (nativeWindowHandle is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nativeWindowHandle));
        }

        var bounds = captureBounds ?? new UiCaptureBounds(
            _options.CaptureMaxDepth,
            _options.CaptureMaxElements,
            _options.CaptureMaxValueLength);
        var captureRequest = new ProviderCaptureRequest(
            nativeWindowHandle,
            publishActionRegistry,
            bounds.MaxDepth,
            bounds.MaxElements,
            bounds.MaxValueLength);
        var result = await RequestAsync<
            ProviderCaptureRequest,
            ProviderCaptureResponse>(
            operation,
            captureRequest,
            cancellationToken).ConfigureAwait(false);

        try
        {
            lock (_stateGate)
            {
                ThrowIfGenerationNotReady(result.Generation);
                var response = result.Response;
                if (response.Generation != result.Generation)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_GENERATION_MISMATCH",
                        "The capture response belongs to a stale worker generation.");
                }

                ValidateCaptureResponse(
                    response,
                    captureRequest,
                    nativeWindowHandle,
                    publishActionRegistry);

                var metadata = new ProviderSnapshotMetadata(
                    response.Snapshot.Id,
                    response.Generation,
                    response.RegistryToken,
                    publishActionRegistry
                        && !string.IsNullOrWhiteSpace(response.RegistryToken),
                    response.Diagnostics.ElementCount,
                    response.Diagnostics.Truncated,
                    response.Diagnostics.DurationMs,
                    response.Diagnostics.FailureCode,
                    response.Snapshot.CapturedAtUtc);
                if (_seenSnapshotIds.Count >= MaximumSeenSnapshotIds
                    && !_seenSnapshotIds.ContainsKey(response.Snapshot.Id))
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_SNAPSHOT_HISTORY_CAPACITY",
                        "The bounded host snapshot-identity history is exhausted.");
                }

                if (!_seenSnapshotIds.TryAdd(response.Snapshot.Id, 0)
                    || !_snapshotMetadata.TryAdd(
                        response.Snapshot.Id,
                        metadata))
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_SNAPSHOT_ID_REUSED",
                        "The worker reused a snapshot identifier that the host has already observed.");
                }

                _knownWindows[response.Snapshot.Window.NativeWindowHandle] =
                    new UiWindowCandidate(
                        response.Snapshot.Window.NativeWindowHandle,
                        response.Snapshot.Window.ProcessId,
                        response.Snapshot.Window.ProcessName,
                        response.Snapshot.Window.Title);

                if (metadata.ActionCapable)
                {
                    var previousSnapshotId = Interlocked.Exchange(
                        ref _activeRegistrySnapshotId,
                        response.Snapshot.Id);
                    MarkSnapshotReadOnly(previousSnapshotId);
                    try
                    {
                        _registryMirror?.PublishExternal(
                            response.Snapshot.Id,
                            metadata.ElementCount);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Exchange(
                            ref _activeRegistrySnapshotId,
                            null);
                        _snapshotMetadata[response.Snapshot.Id] = metadata with
                        {
                            RegistryToken = null,
                            ActionCapable = false,
                            FailureCode = "PROVIDER_REGISTRY_MIRROR_FAILED"
                        };
                        try
                        {
                            _registryMirror?.Invalidate();
                        }
                        catch
                        {
                            // The supervisor registry remains fail-closed.
                        }

                        throw new ProviderProtocolException(
                            "PROVIDER_REGISTRY_MIRROR_FAILED",
                            "The local action registry mirror could not be published.",
                            ex);
                    }
                }

                TrimSnapshotMetadata();
                return response.Snapshot;
            }
        }
        catch (ProviderProtocolException ex)
            when (IsWorkerResponseIntegrityFailure(ex.ErrorCode))
        {
            await FailGenerationAsync(
                result.Generation,
                ex.ErrorCode).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ProviderRequestResult<TResponse>> RequestAsync<
        TRequest,
        TResponse>(
        ProviderOperation operation,
        TRequest request,
        CancellationToken cancellationToken,
        long? requiredGeneration = null,
        bool failGenerationOnCancellation = false)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        using var linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetime.Token);
        await EnsureReadyAsync(linkedCancellation.Token).ConfigureAwait(false);
        await _requestGate.WaitAsync(linkedCancellation.Token)
            .ConfigureAwait(false);
        lock (_stateGate)
        {
            if (Volatile.Read(ref _stopping) != 0)
            {
                _requestGate.Release();
                throw new ProviderProtocolException(
                    "PROVIDER_STOPPING",
                    "The provider supervisor is stopping.");
            }

            Interlocked.Increment(ref _activeRequests);
        }

        try
        {
            ProviderClient client;
            long generation;
            lock (_stateGate)
            {
                if (_health.State is not ProviderSupervisorState.Ready)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_UNAVAILABLE",
                        "The provider worker is not ready.");
                }

                if (requiredGeneration is long required
                    && _generation != required)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_GENERATION_STALE",
                        "The provider request belongs to a stale worker generation.");
                }

                client = _client
                    ?? throw new ProviderProtocolException(
                        "PROVIDER_UNAVAILABLE",
                        "The provider worker is not ready.");
                generation = _generation;
            }

            try
            {
                var response = await client.SendAsync<TRequest, TResponse>(
                    operation,
                    request,
                    _options.RequestTimeout,
                    linkedCancellation.Token).ConfigureAwait(false);
                return new ProviderRequestResult<TResponse>(
                    response,
                    generation);
            }
            catch (Exception ex) when (ex is ProviderRequestTimeoutException
                or ProviderProtocolException
                or IOException
                or ObjectDisposedException)
            {
                var failureCode = FailureCode(ex);
                await FailGenerationAsync(
                    generation,
                    failureCode).ConfigureAwait(false);
                if (IsSecondaryTransportFailure(failureCode))
                {
                    var finalFailureCode = GenerationFailureCode(
                        generation,
                        failureCode);
                    if (!string.Equals(
                            finalFailureCode,
                            failureCode,
                            StringComparison.Ordinal))
                    {
                        throw new ProviderProtocolException(
                            finalFailureCode,
                            "The provider request failed with the generation's authoritative failure.",
                            ex);
                    }
                }

                throw;
            }
            catch (OperationCanceledException)
                when (linkedCancellation.IsCancellationRequested)
            {
                if (failGenerationOnCancellation
                    && Volatile.Read(ref _stopping) == 0)
                {
                    await FailGenerationAsync(
                        generation,
                        "PROVIDER_REQUEST_CANCELLED").ConfigureAwait(false);
                }

                throw;
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeRequests);
            _requestGate.Release();
        }
    }

    private async Task EnsureReadyAsync(
        CancellationToken cancellationToken)
    {
        Task readinessTask;
        lock (_stateGate)
        {
            if (Volatile.Read(ref _mutationSafetyFaulted) != 0)
            {
                throw new ProviderProtocolException("PROVIDER_ACTION_AUTHORITY_REVOKED",
                    "The provider action authority requires explicit operator disposal.");
            }
            if (_health.State == ProviderSupervisorState.Ready)
            {
                return;
            }

            if (Volatile.Read(ref _stopping) != 0)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_STOPPING",
                    "The provider supervisor is stopping.");
            }

            if (_health.State == ProviderSupervisorState.Faulted)
            {
                throw new ProviderProtocolException(
                    _health.LastFailureCode
                        ?? "PROVIDER_RESTART_BUDGET_EXHAUSTED",
                    "The provider supervisor is in a stable faulted state.");
            }

            if (_readinessTask is null || _readinessTask.IsCompleted)
            {
                _readinessTask = StartWithLifecycleAsync();
                ObserveBackgroundTask(_readinessTask);
            }

            readinessTask = _readinessTask;
        }

        await readinessTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (Health.State != ProviderSupervisorState.Ready)
        {
            var health = Health;
            throw new ProviderProtocolException(
                health.LastFailureCode ?? "PROVIDER_UNAVAILABLE",
                "The provider worker did not reach the ready state.");
        }
    }

    private async Task StartWithLifecycleAsync()
    {
        await _lifecycleGate.WaitAsync(CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            if (Health.State == ProviderSupervisorState.Ready
                || Volatile.Read(ref _stopping) != 0)
            {
                return;
            }

            await StartWithPolicyCoreAsync(_lifetime.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StartWithPolicyCoreAsync(
        CancellationToken cancellationToken)
    {
        while (Volatile.Read(ref _stopping) == 0)
        {
            try
            {
                await StartWorkerAttemptCoreAsync(cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref _stopping) != 0
                    || cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(
                        "Provider startup was canceled by supervisor shutdown.",
                        ex,
                        cancellationToken);
                }

                var failureCode = FailureCode(ex);
                if (IsNonrecoverableStartupFailure(ex))
                {
                    SetHealth(
                        ProviderSupervisorState.Faulted,
                        failureCode: failureCode);
                    throw;
                }

                if (!_restartBudget.TryConsume(
                        DateTimeOffset.UtcNow,
                        out var backoff))
                {
                    SetHealth(
                        ProviderSupervisorState.Faulted,
                        failureCode: failureCode);
                    throw;
                }

                SetHealth(
                    ProviderSupervisorState.Restarting,
                    failureCode: failureCode,
                    incrementRestart: true);
                await Task.Delay(backoff, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        throw new ProviderProtocolException(
            "PROVIDER_STOPPING",
            "The provider supervisor is stopping.");
    }

    private async Task StartWorkerAttemptCoreAsync(
        CancellationToken cancellationToken)
    {
        NamedPipeServerStream? pipe = null;
        Process? process = null;
        KillOnCloseProcessJob? workerJob = null;
        ProviderClient? client = null;
        var startupStage = "package identity";
        try
        {
            Volatile.Write(ref _packageIdentityVerified, 0);
            SetHealth(ProviderSupervisorState.Starting);
            ProviderPackageIdentityVerification identity;
            try
            {
                var verificationTask = Task.Run(
                    () => _packageIdentityVerifier.Verify(
                        _options.WorkerExecutablePath),
                    CancellationToken.None);
                ObserveBackgroundTask(verificationTask);
                identity = await verificationTask.WaitAsync(
                    _options.StartupTimeout,
                    cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException(
                        "The package identity verifier returned no result.");
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_PACKAGE_IDENTITY_INVALID",
                    "The provider worker package identity could not be verified.",
                    ex);
            }

            Volatile.Write(
                ref _packageIdentityVerified,
                identity.Verified ? 1 : 0);
            if (!identity.Verified)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_PACKAGE_IDENTITY_INVALID",
                    "The provider worker package identity was not verified.");
            }

            var generation = checked(++_generation);
            var nonce = CreateNonce();
            var pipeName =
                $"agentaccess-provider-{Environment.ProcessId}-{Guid.NewGuid():N}";
            startupStage = "pipe creation";
            pipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                inBufferSize: 64 * 1024,
                outBufferSize: 64 * 1024);

            var startInfo = new ProcessStartInfo
            {
                FileName = _options.WorkerExecutablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory
            };
            startInfo.ArgumentList.Add("--pipe");
            startInfo.ArgumentList.Add(pipeName);
            startInfo.ArgumentList.Add("--nonce");
            startInfo.ArgumentList.Add(nonce);
            startInfo.ArgumentList.Add("--generation");
            startInfo.ArgumentList.Add(generation.ToString(
                System.Globalization.CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--parent-pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(
                System.Globalization.CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--max-frame-bytes");
            startInfo.ArgumentList.Add(_options.MaximumFrameBytes.ToString(
                System.Globalization.CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--heartbeat-interval-ms");
            startInfo.ArgumentList.Add(checked((int)Math.Ceiling(
                _options.HeartbeatInterval.TotalMilliseconds)).ToString(
                    System.Globalization.CultureInfo.InvariantCulture));

            startupStage = "process start";
            process = Process.Start(startInfo)
                ?? throw new ProviderProtocolException(
                    "PROVIDER_START_FAILED",
                    "The provider worker process could not be started.");
            // Provider diagnostics are untrusted and never an external surface.
            // Drain both streams without retaining, logging, or forwarding bytes.
            ObserveBackgroundTask(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null));
            ObserveBackgroundTask(process.StandardError.BaseStream.CopyToAsync(Stream.Null));
            try
            {
                workerJob = KillOnCloseProcessJob.Assign(process);
            }
            catch (Exception jobException)
            {
                if (process.HasExited)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_PROCESS_EXITED",
                        "The provider worker exited before entering its kill-on-close job boundary.",
                        jobException);
                }

                throw new ProviderProtocolException(
                    "PROVIDER_JOB_ASSIGNMENT_FAILED",
                    "The provider worker could not enter its kill-on-close job boundary.",
                    jobException);
            }
            process.EnableRaisingEvents = true;
            SetHealth(
                ProviderSupervisorState.Starting,
                process.Id,
                DateTimeOffset.UtcNow);

            startupStage = "pipe connection";
            using (var connectionDeadline =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken))
            {
                connectionDeadline.CancelAfter(_options.StartupTimeout);
                var connectionTask = pipe.WaitForConnectionAsync(
                    connectionDeadline.Token);
                var processExitTask = process.WaitForExitAsync(
                    connectionDeadline.Token);
                try
                {
                    var completed = await Task.WhenAny(
                        connectionTask,
                        processExitTask).ConfigureAwait(false);
                    if (completed == processExitTask)
                    {
                        await processExitTask.ConfigureAwait(false);
                        connectionDeadline.Cancel();
                        await ObserveStartupRaceTaskAsync(connectionTask)
                            .ConfigureAwait(false);
                        throw new ProviderProtocolException(
                            "PROVIDER_PROCESS_EXITED",
                            "The provider worker exited before connecting its private pipe.");
                    }

                    await connectionTask.ConfigureAwait(false);
                    connectionDeadline.Cancel();
                    await ObserveStartupRaceTaskAsync(processExitTask)
                        .ConfigureAwait(false);
                    if (process.HasExited)
                    {
                        throw new ProviderProtocolException(
                            "PROVIDER_PROCESS_EXITED",
                            "The provider worker exited during private-pipe startup.");
                    }
                }
                catch (OperationCanceledException ex)
                    when (connectionDeadline.IsCancellationRequested
                        && !cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        "The provider pipe connection exceeded its bounded deadline.",
                        ex);
                }
            }
            client = new ProviderClient(
                pipe,
                generation,
                _options.MaximumFrameBytes);
            client.EventReceived += HandleEventAsync;
            startupStage = "handshake";
            await client.HandshakeAsync(
                nonce,
                process.Id,
                Environment.ProcessId,
                AgentAccessVersion.Product,
                _options.StartupTimeout,
                cancellationToken).ConfigureAwait(false);

            lock (_stateGate)
            {
                _pipe = pipe;
                _worker = process;
                _workerJob = workerJob;
                _client = client;
                _health = NewHealth(
                    ProviderSupervisorState.Ready,
                    process.Id,
                    DateTimeOffset.UtcNow,
                    restartCount: _health.RestartCount);
            }

            process.Exited += (_, _) =>
                ObserveBackgroundTask(MonitorProcessExitAsync(
                    client,
                    generation));
            _heartbeatMonitor = MonitorHeartbeatAsync(
                client,
                generation,
                _lifetime.Token);
            ObserveBackgroundTask(_heartbeatMonitor);
            _connectionMonitor = MonitorConnectionAsync(
                client,
                generation,
                _lifetime.Token);
            ObserveBackgroundTask(_connectionMonitor);
        }
        catch (Exception ex)
        {
            var startupFailure = NormalizeStartupFailure(ex, startupStage);
            var processExitedBeforeCleanup = false;
            if (process is not null
                && startupStage == "handshake"
                && ex is not OperationCanceledException
                && IsHandshakeTransportFailure(startupFailure))
            {
                try
                {
                    if (!process.HasExited)
                    {
                        await process.WaitForExitAsync(CancellationToken.None)
                            .WaitAsync(
                                TimeSpan.FromMilliseconds(100),
                                CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    processExitedBeforeCleanup = process.HasExited;
                }
                catch (TimeoutException)
                {
                    // A live process retains the original handshake failure.
                }
                catch (InvalidOperationException)
                {
                    // Startup cleanup below remains authoritative.
                }
            }

            ProviderProtocolException? terminationFailure = null;
            Exception? cleanupFailure = null;
            var workerJobCleaned = workerJob is null;
            try
            {
                workerJob?.Dispose();
                workerJobCleaned = true;
            }
            catch (Exception cleanupException)
            {
                cleanupFailure = cleanupException;
            }

            var processTerminated = process is null;
            try
            {
                if (process is not null)
                {
                    await TerminateProcessAsync(process)
                        .ConfigureAwait(false);
                }

                processTerminated = true;
            }
            catch (ProviderProtocolException terminationException)
            {
                terminationFailure = terminationException;
            }

            var clientCleaned = client is null;
            try
            {
                if (client is not null)
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }

                clientCleaned = true;
            }
            catch (Exception cleanupException)
            {
                cleanupFailure ??= cleanupException;
            }

            var pipeCleaned = pipe is null;
            try
            {
                pipe?.Dispose();
                pipeCleaned = true;
            }
            catch (Exception cleanupException)
            {
                cleanupFailure ??= cleanupException;
            }

            var processCleaned = process is null;
            if (processTerminated)
            {
                try
                {
                    process?.Dispose();
                    processCleaned = true;
                }
                catch (Exception cleanupException)
                {
                    cleanupFailure ??= cleanupException;
                }
            }

            if (!workerJobCleaned
                || !processCleaned
                || !clientCleaned
                || !pipeCleaned)
            {
                lock (_stateGate)
                {
                    if (!workerJobCleaned)
                    {
                        _workerJob = workerJob;
                    }

                    if (!processCleaned)
                    {
                        _worker = process;
                    }

                    if (!clientCleaned)
                    {
                        _client = client;
                    }

                    if (!pipeCleaned)
                    {
                        _pipe = pipe;
                    }
                }
            }

            if (terminationFailure is null
                && cleanupFailure is null
                && ex is OperationCanceledException
                && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            var normalized = terminationFailure
                ?? (cleanupFailure is null
                    ? null
                    : new ProviderProtocolException(
                        "PROVIDER_STARTUP_CLEANUP_FAILED",
                        "Provider startup resources could not be cleaned up.",
                        cleanupFailure))
                ?? (processExitedBeforeCleanup
                    ? new ProviderProtocolException(
                        "PROVIDER_PROCESS_EXITED",
                        "The provider worker exited during its startup handshake.",
                        startupFailure)
                    : startupFailure);
            SetHealth(
                ProviderSupervisorState.Degraded,
                failureCode: normalized.ErrorCode);
            throw normalized;
        }
    }

    private async Task MonitorHeartbeatAsync(
        ProviderClient client,
        long generation,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(
                    _options.HeartbeatInterval,
                    cancellationToken).ConfigureAwait(false);
                var heartbeat = client.LastHeartbeatUtc == default
                    ? DateTimeOffset.UtcNow
                    : client.LastHeartbeatUtc;
                UpdateHeartbeat(heartbeat);
                var heartbeatAge = DateTimeOffset.UtcNow - heartbeat;
                if (heartbeatAge >= _options.HeartbeatTimeout)
                {
                    await FailGenerationAsync(
                        generation,
                        "PROVIDER_HEARTBEAT_LOST").ConfigureAwait(false);
                    return;
                }

                var remainingHeartbeatBudget =
                    _options.HeartbeatTimeout - heartbeatAge;
                var pingTimeout = remainingHeartbeatBudget
                    < _options.RequestTimeout
                        ? remainingHeartbeatBudget
                        : _options.RequestTimeout;
                var heartbeatBoundedPing = pingTimeout
                    == remainingHeartbeatBudget;
                try
                {
                    _ = await client.PingAsync(
                        pingTimeout,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (ProviderRequestTimeoutException)
                {
                    var currentHeartbeat = client.LastHeartbeatUtc == default
                        ? heartbeat
                        : client.LastHeartbeatUtc;
                    var noNewHeartbeat = currentHeartbeat <= heartbeat;
                    if (noNewHeartbeat && heartbeatBoundedPing
                        || DateTimeOffset.UtcNow - currentHeartbeat
                            >= _options.HeartbeatTimeout)
                    {
                        await FailGenerationAsync(
                            generation,
                            "PROVIDER_HEARTBEAT_LOST").ConfigureAwait(false);
                        return;
                    }

                    throw;
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
        catch (Exception ex)
        {
            await FailGenerationAsync(
                generation,
                FailureCode(ex)).ConfigureAwait(false);
        }
    }

    private async Task MonitorConnectionAsync(
        ProviderClient client,
        long generation,
        CancellationToken cancellationToken)
    {
        try
        {
            await client.Completion.ConfigureAwait(false);
            if (!cancellationToken.IsCancellationRequested)
            {
                await FailGenerationAsync(
                    generation,
                    "PROVIDER_DISCONNECTED").ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
        catch (Exception ex)
        {
            var failureCode = FailureCode(ex);
            if (string.Equals(
                    failureCode,
                    "PROVIDER_DISCONNECTED",
                    StringComparison.Ordinal))
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(25),
                    CancellationToken.None).ConfigureAwait(false);
                if (GenerationProcessHasExited(generation))
                {
                    failureCode = "PROVIDER_PROCESS_EXITED";
                }
            }

            await FailGenerationAsync(
                generation,
                failureCode).ConfigureAwait(false);
        }
    }

    private async Task MonitorProcessExitAsync(
        ProviderClient client,
        long generation)
    {
        var failureCode = "PROVIDER_PROCESS_EXITED";
        try
        {
            await client.Completion
                .WaitAsync(
                    TimeSpan.FromMilliseconds(100),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not TimeoutException)
        {
            var connectionCode = FailureCode(ex);
            if (!IsSecondaryTransportFailure(connectionCode))
            {
                failureCode = connectionCode;
            }
        }
        catch (TimeoutException)
        {
            // Process exit is authoritative when the reader does not finish.
        }

        await FailGenerationAsync(
            generation,
            failureCode).ConfigureAwait(false);
    }

    private async ValueTask HandleEventAsync(
        ProviderEnvelope envelope)
    {
        var item = ProviderJson.ReadPayload<
            ProviderObservationSignalEvent>(envelope);
        if (_observationSinks.TryGetValue(
                item.SessionId,
                out var registration)
            && registration.Generation == envelope.Generation)
        {
            await registration.SignalSink(item.Signal with
            {
                DroppedBefore = item.DroppedBefore
            }).ConfigureAwait(false);
        }
    }

    private Task FailGenerationAsync(
        long generation,
        string failureCode)
    {
        lock (_stateGate)
        {
            if (Volatile.Read(ref _stopping) != 0
                || generation != _generation)
            {
                return Task.CompletedTask;
            }

            var priority = FailureCodePriority(failureCode);
            if (generation == _failedGeneration)
            {
                if (Volatile.Read(ref _failureCodeFrozen) == 0
                    && priority > _failedGenerationCodePriority)
                {
                    _failedGenerationCode = failureCode;
                    _failedGenerationCodePriority = priority;
                    _health = _health with
                    {
                        LastFailureCode = failureCode,
                        LastTransitionAtUtc = DateTimeOffset.UtcNow
                    };
                }

                return _readinessTask ?? Task.CompletedTask;
            }

            _failedGeneration = generation;
            _failedGenerationCode = failureCode;
            _failedGenerationCodePriority = priority;
            Volatile.Write(ref _failureCodeFrozen, 0);
            _health = NewHealth(
                ProviderSupervisorState.Degraded,
                _worker?.Id,
                _health.StartedAtUtc,
                failureCode,
                _health.RestartCount);
            Invalidate();

            _readinessTask = RunGenerationFailureAsync(
                generation,
                failureCode);
            return _readinessTask;
        }
    }

    private async Task RunGenerationFailureAsync(
        long generation,
        string failureCode)
    {
        // Coalesce reader, process-exit, heartbeat, and request observations
        // before freezing one terminal reason. This also guarantees the async
        // lifecycle work never begins while FailGenerationAsync holds the
        // state lock.
        await Task.Delay(
            TimeSpan.FromMilliseconds(25),
            CancellationToken.None).ConfigureAwait(false);
        try
        {
            await FailGenerationCoreAsync(
                generation,
                failureCode).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SetHealth(
                ProviderSupervisorState.Faulted,
                failureCode: FailureCode(ex));
        }
    }

    private async Task FailGenerationCoreAsync(
        long generation,
        string failureCode)
    {
        await _lifecycleGate.WaitAsync(CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopping) != 0
                || generation != _generation)
            {
                return;
            }

            await PromoteSecondaryFailureForProcessExitAsync(generation)
                .ConfigureAwait(false);
            lock (_stateGate)
            {
                failureCode = _failedGenerationCode ?? failureCode;
                if (IsSecondaryTransportFailure(failureCode)
                    && ProcessHasExitedSafely(_worker))
                {
                    failureCode = "PROVIDER_PROCESS_EXITED";
                    _failedGenerationCode = failureCode;
                    _failedGenerationCodePriority = FailureCodePriority(
                        failureCode);
                }

                Volatile.Write(ref _failureCodeFrozen, 1);
            }

            SetHealth(
                ProviderSupervisorState.Degraded,
                failureCode: failureCode);
            var sinks = DetachObservationSinks(generation);
            InvalidateGeneration(generation);
            try
            {
                await StopWorkerCoreAsync(
                    graceful: false,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (ProviderProtocolException ex)
            {
                SetHealth(
                    ProviderSupervisorState.Faulted,
                    failureCode: ex.ErrorCode);
                await NotifyGenerationLostAsync(sinks).ConfigureAwait(false);
                return;
            }

            await NotifyGenerationLostAsync(sinks).ConfigureAwait(false);
            if (Volatile.Read(ref _stopping) != 0)
            {
                return;
            }

            if (Volatile.Read(ref _mutationSafetyFaulted) != 0)
            {
                SetHealth(ProviderSupervisorState.Faulted, failureCode: failureCode);
                return;
            }

            if (!_restartBudget.TryConsume(
                DateTimeOffset.UtcNow,
                out var backoff))
            {
                SetHealth(
                    ProviderSupervisorState.Faulted,
                    failureCode: failureCode);
                return;
            }

            SetHealth(
                ProviderSupervisorState.Restarting,
                failureCode: failureCode,
                incrementRestart: true);
            try
            {
                await Task.Delay(backoff, _lifetime.Token)
                    .ConfigureAwait(false);
                if (Volatile.Read(ref _stopping) == 0)
                {
                    await StartWithPolicyCoreAsync(_lifetime.Token)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
                when (_lifetime.IsCancellationRequested)
            {
                // Mandatory host shutdown owns the remaining cleanup.
            }
            catch
            {
                // StartWithPolicyCoreAsync records the stable failure state.
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private IReadOnlyList<Func<UiObservationSignal, ValueTask>>
        DetachObservationSinks(long? generation = null)
    {
        var sinks = new List<Func<UiObservationSignal, ValueTask>>();
        foreach (var pair in _observationSinks.ToArray())
        {
            if (generation is long requiredGeneration
                && pair.Value.Generation != requiredGeneration)
            {
                continue;
            }

            if (_observationSinks.TryRemove(
                    new KeyValuePair<string, ObservationSinkRegistration>(
                        pair.Key,
                        pair.Value)))
            {
                sinks.Add(pair.Value.SignalSink);
                _observationCapacity.Release();
            }
        }

        return sinks;
    }

    private void RemoveObservationSink(
        string sessionId,
        long generation)
    {
        if (_observationSinks.TryGetValue(
                sessionId,
                out var registration)
            && registration.Generation == generation
            && _observationSinks.TryRemove(
                new KeyValuePair<string, ObservationSinkRegistration>(
                    sessionId,
                    registration)))
        {
            _observationCapacity.Release();
        }
    }

    private static async Task NotifyGenerationLostAsync(
        IReadOnlyList<Func<UiObservationSignal, ValueTask>> sinks)
    {
        if (sinks.Count == 0)
        {
            return;
        }

        var signal = new UiObservationSignal(
            UiObservationSignalKind.ProviderGenerationLost,
            DateTimeOffset.UtcNow,
            "PROVIDER_GENERATION_LOST");
        var notifications = sinks.Select(async sink =>
        {
            try
            {
                await Task.Run(
                    async () => await sink(signal).ConfigureAwait(false),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Observation consumers cannot fail worker recovery.
            }
        });
        try
        {
            await Task.WhenAll(notifications)
                .WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Notification is bounded; physical termination is authoritative.
        }
    }

    private async Task StopWorkerCoreAsync(
        bool graceful,
        CancellationToken cancellationToken)
    {
        ProviderClient? client;
        Process? process;
        KillOnCloseProcessJob? workerJob;
        NamedPipeServerStream? pipe;
        lock (_stateGate)
        {
            client = _client;
            process = _worker;
            workerJob = _workerJob;
            pipe = _pipe;
        }

        if (graceful && client is not null)
        {
            try
            {
                using var shutdownDeadline =
                    CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);
                shutdownDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                _ = await client.SendAsync<object, ProviderShutdownResponse>(
                    ProviderOperation.Shutdown,
                    new { },
                    TimeSpan.FromSeconds(2),
                    shutdownDeadline.Token).ConfigureAwait(false);
            }
            catch
            {
                // Physical termination below is authoritative.
            }
        }

        ProviderProtocolException? terminationFailure = null;
        Exception? cleanupFailure = null;
        var workerJobCleaned = workerJob is null;
        try
        {
            workerJob?.Dispose();
            workerJobCleaned = true;
        }
        catch (Exception ex)
        {
            cleanupFailure = ex;
        }

        if (process is not null)
        {
            try
            {
                await TerminateProcessAsync(process).ConfigureAwait(false);
            }
            catch (ProviderProtocolException ex)
            {
                terminationFailure = ex;
            }
        }

        var pipeCleaned = pipe is null;
        try
        {
            pipe?.Dispose();
            pipeCleaned = true;
        }
        catch (Exception ex)
        {
            cleanupFailure = ex;
        }

        var clientCleaned = client is null;
        try
        {
            if (client is not null)
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }

            clientCleaned = true;
        }
        catch (Exception ex)
        {
            cleanupFailure ??= ex;
        }

        var processCleaned = process is null;
        if (terminationFailure is null)
        {
            try
            {
                process?.Dispose();
                processCleaned = true;
            }
            catch (Exception ex)
            {
                cleanupFailure ??= ex;
            }
        }

        lock (_stateGate)
        {
            if (clientCleaned && ReferenceEquals(_client, client))
            {
                _client = null;
            }

            if (pipeCleaned && ReferenceEquals(_pipe, pipe))
            {
                _pipe = null;
            }

            if (processCleaned && ReferenceEquals(_worker, process))
            {
                _worker = null;
            }

            if (workerJobCleaned
                && ReferenceEquals(_workerJob, workerJob))
            {
                _workerJob = null;
            }
        }

        if (terminationFailure is not null)
        {
            throw terminationFailure;
        }

        if (cleanupFailure is not null)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CLEANUP_FAILED",
                "The provider worker resources could not be cleaned up.",
                cleanupFailure);
        }
    }

    private static async Task TerminateProcessAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None)
                    .WaitAsync(
                        TimeSpan.FromSeconds(5),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }

            if (!process.HasExited)
            {
                throw new InvalidOperationException(
                    "The provider worker remained alive after termination.");
            }
        }
        catch (Exception ex) when (ex is not ProviderProtocolException)
        {
            try
            {
                if (process.HasExited)
                {
                    return;
                }
            }
            catch
            {
                // Preserve the original termination failure.
            }

            throw new ProviderProtocolException(
                "PROVIDER_TERMINATION_FAILED",
                "The provider worker could not be terminated within the bounded deadline.",
                ex);
        }
    }

    private void InvalidateGeneration(long generation)
    {
        Invalidate();
        foreach (var pair in _snapshotMetadata
            .Where(pair => pair.Value.Generation == generation)
            .ToArray())
        {
            _snapshotMetadata[pair.Key] = pair.Value with
            {
                RegistryToken = null,
                ActionCapable = false,
                FailureCode = pair.Value.FailureCode
                    ?? "PROVIDER_GENERATION_LOST"
            };
        }

        _knownWindows.Clear();
    }

    private void MarkSnapshotReadOnly(string? snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            return;
        }

        while (_snapshotMetadata.TryGetValue(snapshotId, out var metadata))
        {
            var readOnly = metadata with
            {
                RegistryToken = null,
                ActionCapable = false
            };
            if (_snapshotMetadata.TryUpdate(
                    snapshotId,
                    readOnly,
                    metadata))
            {
                return;
            }
        }
    }

    private void TrimSnapshotMetadata()
    {
        if (_snapshotMetadata.Count <= 200)
        {
            return;
        }

        var activeSnapshotId = CurrentSnapshotId;
        foreach (var item in _snapshotMetadata.Values
            .Where(metadata => !string.Equals(
                metadata.SnapshotId,
                activeSnapshotId,
                StringComparison.Ordinal))
            .OrderBy(metadata => metadata.CapturedAtUtc)
            .Take(_snapshotMetadata.Count - 200)
            .ToArray())
        {
            _snapshotMetadata.TryRemove(item.SnapshotId, out _);
        }
    }

    private void ThrowIfGenerationNotReady(long generation)
    {
        if (_health.State is not ProviderSupervisorState.Ready
            || _generation != generation
            || _failedGeneration == generation)
        {
            throw new ProviderProtocolException(
                "PROVIDER_GENERATION_STALE",
                "The provider response belongs to a generation that is no longer ready.");
        }
    }

    private readonly record struct ProviderRequestResult<TResponse>(
        TResponse Response,
        long Generation);

    private sealed record ObservationSinkRegistration(
        long Generation,
        Func<UiObservationSignal, ValueTask> SignalSink);

    private bool GenerationProcessHasExited(long generation)
    {
        lock (_stateGate)
        {
            if (_generation != generation)
            {
                return false;
            }

            return ProcessHasExitedSafely(_worker);
        }
    }

    private static bool ProcessHasExitedSafely(Process? process)
    {
        if (process is null)
        {
            return false;
        }

        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private string GenerationFailureCode(
        long generation,
        string fallback)
    {
        lock (_stateGate)
        {
            return _failedGeneration == generation
                ? _failedGenerationCode ?? fallback
                : fallback;
        }
    }

    private async Task PromoteSecondaryFailureForProcessExitAsync(
        long generation)
    {
        Process? process;
        lock (_stateGate)
        {
            if (_generation != generation
                || _failedGeneration != generation
                || !IsSecondaryTransportFailure(
                    _failedGenerationCode ?? string.Empty))
            {
                return;
            }

            process = _worker;
        }

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                await process.WaitForExitAsync(CancellationToken.None)
                    .WaitAsync(
                        TimeSpan.FromMilliseconds(100),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (TimeoutException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        catch (System.ComponentModel.Win32Exception)
        {
            return;
        }

        catch (NotSupportedException)
        {
            return;
        }

        lock (_stateGate)
        {
            if (_generation == generation
                && _failedGeneration == generation
                && Volatile.Read(ref _failureCodeFrozen) == 0
                && IsSecondaryTransportFailure(
                    _failedGenerationCode ?? string.Empty))
            {
                _failedGenerationCode = "PROVIDER_PROCESS_EXITED";
                _failedGenerationCodePriority = FailureCodePriority(
                    _failedGenerationCode);
            }
        }
    }

    private static void ObserveBackgroundTask(Task task)
    {
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted
                | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task ObserveStartupRaceTaskAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // The startup winner owns the exact terminal classification.
        }
    }

    private static bool IsWorkerResponseIntegrityFailure(
        string failureCode) =>
        failureCode is "PROVIDER_WINDOW_LIST_INVALID"
            or "PROVIDER_GENERATION_MISMATCH"
            or "PROVIDER_CAPTURE_WINDOW_MISMATCH"
            or "PROVIDER_CAPTURE_BOUNDS_MISMATCH"
            or "PROVIDER_CAPTURE_DIAGNOSTICS_MISMATCH"
            or "PROVIDER_CAPTURE_DIAGNOSTICS_INVALID"
            or "PROVIDER_CAPTURE_RESPONSE_INVALID"
            or "PROVIDER_CAPTURE_CONTENT_BOUNDS_EXCEEDED"
            or "PROVIDER_CAPTURE_GRAPH_INVALID"
            or "PROVIDER_PASSWORD_VALUE_EXPOSED"
            or "PROVIDER_SNAPSHOT_SCHEMA_MISMATCH"
            or "PROVIDER_REGISTRY_TOKEN_INVALID"
            or "PROVIDER_SNAPSHOT_ID_REUSED"
            or "PROVIDER_SNAPSHOT_HISTORY_CAPACITY"
            or "PROVIDER_ACTION_RESULT_MISMATCH"
            or "PROVIDER_ACTION_RESULT_INVALID"
            or "PROVIDER_REGISTRY_INVALIDATION_MISSING";

    private static void ValidateCaptureResponse(
        ProviderCaptureResponse response,
        ProviderCaptureRequest request,
        long? expectedWindowHandle,
        bool publishActionRegistry)
    {
        if (response.Snapshot is null
            || response.Diagnostics is null
            || response.Snapshot.Window is null
            || response.Snapshot.Elements is null
            || string.IsNullOrWhiteSpace(response.Snapshot.Id)
            || string.IsNullOrWhiteSpace(
                response.Snapshot.Window.ElementId)
            || response.Snapshot.Window.Title is null
            || response.Snapshot.Window.ProcessId < 0
            || response.Snapshot.Window.NativeWindowHandle <= 0)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_RESPONSE_INVALID",
                "The provider returned an incomplete or invalid snapshot graph.");
        }

        if (!string.Equals(
                response.Snapshot.SchemaVersion,
                AgentAccessVersion.UiSnapshotSchema,
                StringComparison.Ordinal))
        {
            throw new ProviderProtocolException(
                "PROVIDER_SNAPSHOT_SCHEMA_MISMATCH",
                "The provider snapshot schema did not match the host schema.");
        }

        if (expectedWindowHandle is long expectedHandle
            && response.Snapshot.Window.NativeWindowHandle
                != expectedHandle)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_WINDOW_MISMATCH",
                "The capture response belongs to a different native window handle.");
        }

        if (response.Snapshot.MaxDepth != request.MaxDepth
            || response.Snapshot.MaxElements != request.MaxElements)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_BOUNDS_MISMATCH",
                "The capture response did not preserve the exact requested traversal bounds.");
        }

        if (response.Diagnostics.ElementCount
                != response.Snapshot.Elements.Count
            || response.Diagnostics.Truncated
                != response.Snapshot.Truncated)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_DIAGNOSTICS_MISMATCH",
                "The capture diagnostics did not match the returned snapshot.");
        }

        if (!double.IsFinite(response.Diagnostics.DurationMs)
            || response.Diagnostics.DurationMs < 0
            || response.Diagnostics.FailureCode is { } failureCode
                && !ProviderProtocolValidator.IsBoundedCode(failureCode))
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_DIAGNOSTICS_INVALID",
                "The provider returned invalid or unbounded capture diagnostics.");
        }

        if (response.Snapshot.Elements.Count > request.MaxElements)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_CONTENT_BOUNDS_EXCEEDED",
                "The provider snapshot exceeded the requested element bound.");
        }

        var elementIds = new HashSet<string>(StringComparer.Ordinal);
        var elementsById = new Dictionary<string, UiElement>(
            StringComparer.Ordinal);
        foreach (UiElement? element in response.Snapshot.Elements)
        {
            if (element is null
                || element.State is null
                || element.Bounds is null
                || element.SupportedPatterns is null
                || element.SupportedActions is null
                || element.Children is null
                || element.RuntimeId is null
                || string.IsNullOrWhiteSpace(element.Id)
                || element.Role is null
                || element.Name is null
                || element.AutomationId is null
                || element.ClassName is null
                || element.FrameworkId is null
                || element.LocalizedControlType is null
                || string.IsNullOrWhiteSpace(element.Fingerprint)
                || !elementIds.Add(element.Id)
                || element.Children.Distinct(StringComparer.Ordinal).Count()
                    != element.Children.Count
                || element.SupportedPatterns
                    .Distinct(StringComparer.Ordinal).Count()
                    != element.SupportedPatterns.Count
                || element.SupportedActions.Distinct().Count()
                    != element.SupportedActions.Count)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_CAPTURE_RESPONSE_INVALID",
                    "The provider returned an incomplete or duplicate element graph.");
            }

            if (element.Depth < 0
                || element.Depth > request.MaxDepth
                || element.Value?.Length > request.MaxValueLength)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_CAPTURE_CONTENT_BOUNDS_EXCEEDED",
                    "The provider snapshot exceeded the requested depth or value bound.");
            }

            if (element.State.Password && element.Value is not null)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_PASSWORD_VALUE_EXPOSED",
                    "A provider snapshot attempted to expose a password value.");
            }

            elementsById.Add(element.Id, element);
        }

        if (!elementsById.TryGetValue(
                response.Snapshot.Window.ElementId,
                out var root)
            || root.ParentId is not null
            || root.Depth != 0
            || root.ProcessId != response.Snapshot.Window.ProcessId
            || root.NativeWindowHandle
                != response.Snapshot.Window.NativeWindowHandle
            || response.Snapshot.FocusedElementId is { } focusedElementId
                && !elementsById.ContainsKey(focusedElementId))
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_GRAPH_INVALID",
                "The provider snapshot root or focused-element reference was invalid.");
        }

        var focusedElements = elementsById.Values
            .Where(element => element.State.Focused)
            .ToArray();
        if (focusedElements.Length > 1
            || response.Snapshot.FocusedElementId is { } focusedId
                && (focusedElements.Length != 1
                    || !string.Equals(
                        focusedElements[0].Id,
                        focusedId,
                        StringComparison.Ordinal))
            || response.Snapshot.FocusedElementId is null
                && focusedElements.Length != 0)
        {
            throw new ProviderProtocolException(
                "PROVIDER_CAPTURE_GRAPH_INVALID",
                "The provider snapshot focus identity was inconsistent.");
        }

        foreach (var element in elementsById.Values)
        {
            if (ReferenceEquals(element, root))
            {
                continue;
            }

            if (element.ParentId is not { } parentId
                || !elementsById.TryGetValue(parentId, out var parent)
                || element.Depth != parent.Depth + 1
                || !parent.Children.Contains(
                    element.Id,
                    StringComparer.Ordinal))
            {
                throw new ProviderProtocolException(
                    "PROVIDER_CAPTURE_GRAPH_INVALID",
                    "The provider snapshot parent and depth relationships were invalid.");
            }
        }

        foreach (var element in elementsById.Values)
        {
            foreach (var childId in element.Children)
            {
                if (!elementsById.TryGetValue(childId, out var child)
                    || !string.Equals(
                        child.ParentId,
                        element.Id,
                        StringComparison.Ordinal))
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_CAPTURE_GRAPH_INVALID",
                        "The provider snapshot child references were invalid.");
                }
            }
        }

        var registryTokenValid = publishActionRegistry
            ? !string.IsNullOrWhiteSpace(response.RegistryToken)
                && response.RegistryToken.Length
                    <= ProviderProtocolConstants.MaximumRegistryTokenLength
            : response.RegistryToken is null;
        if (!registryTokenValid)
        {
            throw new ProviderProtocolException(
                "PROVIDER_REGISTRY_TOKEN_INVALID",
                "The capture response registry token did not match the requested capture mode.");
        }
    }

    private static int FailureCodePriority(string failureCode)
    {
        // Only secondary transport/liveness observations may replace one
        // another during generation-failure arbitration. Every other exact
        // provider error is the authoritative protocol or integrity cause.
        return failureCode switch
        {
            "PROVIDER_HEARTBEAT_LOST" => 90,
            "PROVIDER_REQUEST_CANCELLED" => 85,
            "PROVIDER_REQUEST_TIMEOUT" => 80,
            "PROVIDER_PROCESS_EXITED" => 70,
            _ when IsSecondaryTransportFailure(failureCode) => 10,
            _ => 100
        };
    }

    private static bool IsSecondaryTransportFailure(string failureCode) =>
        failureCode is
            "PROVIDER_DISCONNECTED"
            or "PROVIDER_IO_FAILURE"
            or "PROVIDER_DISPOSED"
            or "PROVIDER_STOPPED";

    private ProviderHealthSnapshot NewHealth(
        ProviderSupervisorState state,
        int? workerProcessId = null,
        DateTimeOffset? startedAtUtc = null,
        string? failureCode = null,
        int restartCount = 0) =>
        new(
            state,
            _generation,
            workerProcessId,
            startedAtUtc,
            null,
            DateTimeOffset.UtcNow,
            Volatile.Read(ref _activeRequests),
            _observationSinks.Count,
            restartCount,
            _restartBudget.Remaining(DateTimeOffset.UtcNow),
            failureCode,
            ProviderProtocolConstants.SchemaVersion,
            PackageIdentityVerified:
                Volatile.Read(ref _packageIdentityVerified) != 0);

    private void SetHealth(
        ProviderSupervisorState state,
        int? workerProcessId = null,
        DateTimeOffset? startedAtUtc = null,
        string? failureCode = null,
        bool incrementRestart = false)
    {
        lock (_stateGate)
        {
            _health = NewHealth(
                state,
                workerProcessId ?? _worker?.Id,
                startedAtUtc ?? _health.StartedAtUtc,
                failureCode,
                _health.RestartCount + (incrementRestart ? 1 : 0));
        }
    }

    private void UpdateHeartbeat(DateTimeOffset heartbeat)
    {
        lock (_stateGate)
        {
            _health = _health with
            {
                LastHeartbeatUtc = heartbeat
            };
        }
    }

    private static ProviderProtocolException NormalizeStartupFailure(
        Exception exception,
        string startupStage)
    {
        if (exception is ProviderProtocolException protocol)
        {
            return protocol;
        }

        var code = startupStage switch
        {
            "pipe creation" => "PROVIDER_PIPE_CREATE_FAILED",
            "process start" => "PROVIDER_START_FAILED",
            "pipe connection" when exception is TimeoutException =>
                "PROVIDER_PIPE_CONNECT_TIMEOUT",
            "pipe connection" => "PROVIDER_PIPE_CONNECT_FAILED",
            "handshake" when exception is TimeoutException =>
                "PROVIDER_HANDSHAKE_TIMEOUT",
            "handshake" => "PROVIDER_HANDSHAKE_FAILED",
            _ => "PROVIDER_START_FAILED"
        };
        return new ProviderProtocolException(
            code,
            $"Provider {startupStage} failed.",
            exception);
    }

    private static bool IsNonrecoverableStartupFailure(
        Exception exception)
    {
        if (exception is not ProviderProtocolException protocol)
        {
            return false;
        }

        return protocol.ErrorCode is not
            ("PROVIDER_PIPE_CREATE_FAILED"
            or "PROVIDER_START_FAILED"
            or "PROVIDER_PIPE_CONNECT_TIMEOUT"
            or "PROVIDER_PIPE_CONNECT_FAILED"
            or "PROVIDER_HANDSHAKE_TIMEOUT"
            or "PROVIDER_HANDSHAKE_FAILED"
            or "PROVIDER_HANDSHAKE_WRITE_FAILED"
            or "PROVIDER_DISCONNECTED"
            or "PROVIDER_PROCESS_EXITED");
    }

    private static bool IsHandshakeTransportFailure(
        ProviderProtocolException failure) =>
        failure.ErrorCode is
            "PROVIDER_HANDSHAKE_TIMEOUT"
            or "PROVIDER_HANDSHAKE_FAILED"
            or "PROVIDER_HANDSHAKE_WRITE_FAILED"
            or "PROVIDER_DISCONNECTED";

    private static string FailureCode(Exception exception) =>
        exception switch
        {
            ProviderRequestTimeoutException =>
                "PROVIDER_REQUEST_TIMEOUT",
            ProviderProtocolException protocol =>
                protocol.ErrorCode,
            IOException => "PROVIDER_IO_FAILURE",
            ObjectDisposedException => "PROVIDER_DISPOSED",
            TimeoutException => "PROVIDER_TIMEOUT",
            _ => "PROVIDER_FAILURE"
        };

    private static string CreateNonce()
    {
        Span<byte> value = stackalloc byte[32];
        RandomNumberGenerator.Fill(value);
        return Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        // Admission primitives remain managed until collection. Requests that
        // passed their disposed check can still be unwinding from transport
        // cancellation; disposing a semaphore/source here would race their
        // Release/token paths and obscure the provider failure.
    }
}
