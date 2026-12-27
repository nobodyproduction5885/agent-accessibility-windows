using System.Collections.Concurrent;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;

namespace AgentAccess.Provider.Client;

public sealed class ProviderClient : IAsyncDisposable
{
    private const int MaximumAbandonedRequests = 64;
    private static readonly TimeSpan MaximumAbandonedRequestRetention =
        TimeSpan.FromSeconds(5);

    private readonly Stream _stream;
    private readonly object _disposeGate = new();
    private readonly long _generation;
    private readonly int _maximumFrameBytes;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, PendingRequest> _pending =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte>
        _observationOperations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<
        Func<ProviderEnvelope, ValueTask>,
        Task> _quarantinedEventHandlers = new();
    private readonly ProviderObservationEventQueue _events;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource<ProviderEnvelope> _hello =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _reader;
    private readonly Task _eventDispatcher;
    private Task? _disposeTask;
    private long _lastHeartbeatUtcTicks;
    private Exception? _terminalFailure;
    private int _workerProcessId;
    private int _abandonedRequests;
    private int _observationOperationCount;
    private int _disposed;
    private int _handshakeComplete;
    private int _readerTerminated;

    public ProviderClient(
        Stream stream,
        long generation,
        int maximumFrameBytes = ProviderProtocolConstants.DefaultMaxFrameBytes,
        int eventCapacity = 512)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        if (!stream.CanRead || !stream.CanWrite)
        {
            throw new ArgumentException(
                "Provider transport must support reading and writing.",
                nameof(stream));
        }

        if (generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }

        _generation = generation;
        _maximumFrameBytes = Math.Clamp(
            maximumFrameBytes,
            1024,
            ProviderProtocolConstants.MaximumFrameBytes);
        _events = new ProviderObservationEventQueue(
            Math.Clamp(eventCapacity, 16, 8192));
        _reader = ReaderLoopAsync(_lifetime.Token);
        _eventDispatcher = EventDispatchLoopAsync(_lifetime.Token);
        ObserveFault(_hello.Task);
        ObserveFault(_reader);
        ObserveFault(_eventDispatcher);
    }

    public event Func<ProviderEnvelope, ValueTask>? EventReceived;

    public Task Completion => _reader;
    public long Generation => _generation;
    public DateTimeOffset LastHeartbeatUtc
    {
        get
        {
            var ticks = Volatile.Read(ref _lastHeartbeatUtcTicks);
            return ticks == 0
                ? default
                : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }
    public long DroppedEvents => _events.DroppedEvents;

    public async Task HandshakeAsync(
        string expectedNonce,
        int expectedWorkerProcessId,
        int expectedParentProcessId,
        string expectedProductVersion,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedNonce);
        ValidateTimeout(timeout);
        if (expectedWorkerProcessId <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedWorkerProcessId));
        }

        if (expectedParentProcessId <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedParentProcessId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(expectedProductVersion);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        deadline.CancelAfter(timeout);
        var readyWriteStarted = false;
        var readyWritten = false;
        try
        {
            var helloEnvelope = await _hello.Task
                .WaitAsync(deadline.Token)
                .ConfigureAwait(false);
            var hello = ProviderJson.ReadPayload<ProviderHello>(helloEnvelope);
            if (!string.Equals(
                    helloEnvelope.Nonce,
                    expectedNonce,
                    StringComparison.Ordinal)
                || !string.Equals(
                    hello.Nonce,
                    expectedNonce,
                    StringComparison.Ordinal))
            {
                throw new ProviderProtocolException(
                    "PROVIDER_HANDSHAKE_IDENTITY_NONCE_MISMATCH",
                    "Provider worker nonce did not match startup identity.");
            }

            if (hello.WorkerProcessId != expectedWorkerProcessId)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_HANDSHAKE_IDENTITY_WORKER_MISMATCH",
                    "Provider worker process identity did not match the launched process.");
            }

            if (hello.ParentProcessId != expectedParentProcessId)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_HANDSHAKE_IDENTITY_PARENT_MISMATCH",
                    "Provider parent process identity did not match the supervisor.");
            }

            if (!string.Equals(
                    hello.ProductVersion,
                    expectedProductVersion,
                    StringComparison.Ordinal))
            {
                throw new ProviderProtocolException(
                    "PROVIDER_HANDSHAKE_IDENTITY_PRODUCT_MISMATCH",
                    "Provider product version did not match the packaged host.");
            }

            if (!string.Equals(
                    hello.ProtocolVersion,
                    ProviderProtocolConstants.SchemaVersion,
                    StringComparison.Ordinal))
            {
                throw new ProviderProtocolException(
                    "PROVIDER_HANDSHAKE_PROTOCOL_MISMATCH",
                    "Provider protocol version did not match the supervisor.");
            }

            Volatile.Write(ref _workerProcessId, expectedWorkerProcessId);
            // The validated handshake establishes the initial liveness baseline.
            // Only unsolicited Heartbeat envelopes refresh this timestamp after
            // startup; ordinary Ping responses must never mask heartbeat loss.
            Volatile.Write(
                ref _lastHeartbeatUtcTicks,
                DateTimeOffset.UtcNow.UtcTicks);

            var requestId = ProviderRequestId.New();
            var ready = ProviderEnvelope.Create(
                ProviderMessageKind.Ready,
                requestId,
                _generation,
                ProviderOperation.None,
                new ProviderReady(
                    expectedNonce,
                    Environment.ProcessId,
                    AgentAccessVersion.Product,
                    ProviderProtocolConstants.SchemaVersion),
                expectedNonce);
            Volatile.Write(ref _handshakeComplete, 1);
            await WriteAsync(
                ready,
                deadline.Token,
                () => readyWriteStarted = true).ConfigureAwait(false);
            readyWritten = true;
            Volatile.Write(ref _handshakeComplete, 2);
        }
        catch (OperationCanceledException ex)
            when (deadline.IsCancellationRequested
                && !cancellationToken.IsCancellationRequested
                && !_lifetime.IsCancellationRequested)
        {
            if (readyWriteStarted && !readyWritten)
            {
                AbortTransport(new ProviderProtocolException(
                    "PROVIDER_HANDSHAKE_TIMEOUT",
                    "The provider Ready write exceeded its bounded deadline."));
            }
            else if (!readyWritten)
            {
                Volatile.Write(ref _handshakeComplete, 0);
            }

            throw new TimeoutException(
                "The provider handshake exceeded its bounded deadline.",
                ex);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (readyWriteStarted
                && !readyWritten
                && !_lifetime.IsCancellationRequested)
            {
                AbortTransport(new ProviderProtocolException(
                    "PROVIDER_HANDSHAKE_CANCELLED",
                    "The provider Ready write was canceled before completion."));
            }
            else if (!readyWritten)
            {
                Volatile.Write(ref _handshakeComplete, 0);
            }

            throw;
        }
        catch (Exception ex)
            when (readyWriteStarted && !readyWritten)
        {
            if (Volatile.Read(ref _terminalFailure) is not null)
            {
                ThrowIfTransportTerminated();
            }

            var failure = new ProviderProtocolException(
                "PROVIDER_HANDSHAKE_WRITE_FAILED",
                "The provider Ready frame could not be written completely.",
                ex);
            AbortTransport(failure);
            throw failure;
        }
    }

    public async Task<TResponse> SendAsync<TRequest, TResponse>(
        ProviderOperation operation,
        TRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ValidateTimeout(timeout);
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfTransportTerminated();
        if (operation is ProviderOperation.None)
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        if ((operation is ProviderOperation.StartObservation)
                != (request is ProviderStartObservationRequest)
            || (operation is ProviderOperation.StopObservation)
                != (request is ProviderStopObservationRequest))
        {
            throw new ProviderProtocolException(
                "PROVIDER_OPERATION_MISMATCH",
                "The provider observation request payload did not match its operation.");
        }

        var requestId = ProviderRequestId.New();
        var expectedObservationSessionId = request switch
        {
            ProviderStartObservationRequest start => start.SessionId,
            ProviderStopObservationRequest stop => stop.SessionId,
            _ => null
        };
        var pending = new PendingRequest(
            operation,
            expectedObservationSessionId);
        var retainPending = false;
        var requestWriteStarted = false;
        var requestWritten = false;
        var startSessionRegistered = false;
        var observationOperationReserved = false;
        if (expectedObservationSessionId is not null)
        {
            ProviderProtocolValidator.ValidateRequestId(
                expectedObservationSessionId);
            ReserveObservationOperation(expectedObservationSessionId);
            observationOperationReserved = true;
            if (request is ProviderStopObservationRequest
                && !_events.TryReserveSessionId(
                    expectedObservationSessionId))
            {
                ReleaseObservationOperation(expectedObservationSessionId);
                observationOperationReserved = false;
                throw new ProviderProtocolException(
                    "PROVIDER_OBSERVATION_SESSION_HISTORY_CAPACITY",
                    "The bounded provider observation session identity history is exhausted.");
            }
        }

        if (request is ProviderStartObservationRequest startRequest)
        {
            if (!_events.TryRegisterSession(startRequest.SessionId))
            {
                ReleaseObservationOperation(startRequest.SessionId);
                observationOperationReserved = false;
                var reused = _events.HasSeenSessionId(
                    startRequest.SessionId);
                throw new ProviderProtocolException(
                    reused
                        ? "PROVIDER_OBSERVATION_SESSION_REUSED"
                        : "PROVIDER_OBSERVATION_CAPACITY",
                    reused
                        ? "Provider observation session identifiers are one-use within a worker generation."
                        : "The bounded provider observation event capacity is exhausted.");
            }

            startSessionRegistered = true;
        }

        if (!_pending.TryAdd(requestId, pending))
        {
            if (startSessionRegistered)
            {
                _events.RemoveSession(expectedObservationSessionId!);
            }

            if (observationOperationReserved)
            {
                ReleaseObservationOperation(
                    expectedObservationSessionId!);
            }

            throw new InvalidOperationException(
                "Provider request identifier collision.");
        }

        if (Volatile.Read(ref _readerTerminated) != 0)
        {
            _pending.TryRemove(requestId, out _);
            if (observationOperationReserved)
            {
                ReleaseObservationOperation(
                    expectedObservationSessionId!);
            }

            ThrowIfTransportTerminated();
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        deadline.CancelAfter(timeout);
        try
        {
            var envelope = ProviderEnvelope.Create(
                ProviderMessageKind.Request,
                requestId,
                _generation,
                operation,
                request);
            await WriteAsync(
                envelope,
                deadline.Token,
                () => requestWriteStarted = true).ConfigureAwait(false);
            requestWritten = true;

            var response = await pending.Completion.Task
                .WaitAsync(deadline.Token)
                .ConfigureAwait(false);

            if (response.Kind == ProviderMessageKind.Error)
            {
                throw new ProviderProtocolException(
                    response.ErrorCode ?? "PROVIDER_REQUEST_FAILED",
                    response.ErrorMessage
                        ?? "The provider worker rejected the request.");
            }

            if (response.Operation != operation)
            {
                throw new ProviderProtocolException(
                    "PROVIDER_OPERATION_MISMATCH",
                    "The provider response operation did not match the request.");
            }

            return ProviderJson.ReadPayload<TResponse>(response);
        }
        catch (OperationCanceledException)
            when (deadline.IsCancellationRequested
                && !cancellationToken.IsCancellationRequested
                && !_lifetime.IsCancellationRequested)
        {
            if (requestWritten)
            {
                retainPending = RetainAbandonedRequest(
                    requestId,
                    pending,
                    timeout);
            }
            else if (requestWriteStarted)
            {
                AbortTransport(new ProviderProtocolException(
                    "PROVIDER_REQUEST_TIMEOUT",
                    "The provider request write exceeded its bounded deadline."));
            }

            throw new ProviderRequestTimeoutException(
                requestId,
                operation,
                timeout);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (requestWritten)
            {
                retainPending = RetainAbandonedRequest(
                    requestId,
                    pending,
                    timeout);
            }
            else if (requestWriteStarted
                && !_lifetime.IsCancellationRequested)
            {
                AbortTransport(new ProviderProtocolException(
                    "PROVIDER_REQUEST_CANCELLED",
                    "The provider request write was canceled before completion."));
            }

            throw;
        }
        catch (OperationCanceledException)
            when (_lifetime.IsCancellationRequested)
        {
            var terminalFailure = Volatile.Read(ref _terminalFailure);
            if (Volatile.Read(ref _disposed) != 0
                && (terminalFailure is null
                    || terminalFailure is ProviderProtocolException
                    {
                        ErrorCode: "PROVIDER_STOPPED"
                    }))
            {
                throw;
            }

            ThrowIfTransportTerminated();
            throw;
        }
        catch (Exception ex)
            when (requestWriteStarted && !requestWritten)
        {
            if (Volatile.Read(ref _terminalFailure) is not null)
            {
                ThrowIfTransportTerminated();
            }

            var failure = new ProviderProtocolException(
                "PROVIDER_REQUEST_WRITE_FAILED",
                "The provider request frame could not be written completely.",
                ex);
            AbortTransport(failure);
            throw failure;
        }
        finally
        {
            if (!retainPending)
            {
                _pending.TryRemove(requestId, out _);
            }

            if (startSessionRegistered
                && !requestWritten)
            {
                _events.RemoveSession(expectedObservationSessionId!);
            }

            if (observationOperationReserved)
            {
                ReleaseObservationOperation(
                    expectedObservationSessionId!);
            }
        }
    }

    private void ReserveObservationOperation(string sessionId)
    {
        if (!_observationOperations.TryAdd(sessionId, 0))
        {
            throw new ProviderProtocolException(
                "PROVIDER_OBSERVATION_OPERATION_IN_PROGRESS",
                "A provider observation lifecycle operation is already in progress for this session.");
        }

        var count = Interlocked.Increment(
            ref _observationOperationCount);
        if (count
            <= ProviderProtocolConstants.MaximumObservationSessions)
        {
            return;
        }

        _observationOperations.TryRemove(sessionId, out _);
        _ = Interlocked.Decrement(ref _observationOperationCount);
        throw new ProviderProtocolException(
            "PROVIDER_OBSERVATION_CAPACITY",
            "The bounded provider observation lifecycle operation capacity is exhausted.");
    }

    private void ReleaseObservationOperation(string sessionId)
    {
        if (_observationOperations.TryRemove(sessionId, out _))
        {
            _ = Interlocked.Decrement(ref _observationOperationCount);
        }
    }

    private bool RetainAbandonedRequest(
        string requestId,
        PendingRequest pending,
        TimeSpan requestTimeout)
    {
        if (_lifetime.IsCancellationRequested
            || Volatile.Read(ref _readerTerminated) != 0)
        {
            return false;
        }

        while (true)
        {
            var retained = Volatile.Read(ref _abandonedRequests);
            if (retained >= MaximumAbandonedRequests)
            {
                var failure = new ProviderProtocolException(
                    "PROVIDER_ABANDONED_REQUEST_CAPACITY",
                    "The provider exceeded the bounded abandoned-request capacity.");
                AbortTransport(failure);
                throw failure;
            }

            if (Interlocked.CompareExchange(
                    ref _abandonedRequests,
                    retained + 1,
                    retained) == retained)
            {
                break;
            }
        }

        if (!pending.TryAbandon())
        {
            ReleaseAbandonedRequest();
            return false;
        }

        var retention = requestTimeout <= TimeSpan.Zero
            ? TimeSpan.Zero
            : requestTimeout < MaximumAbandonedRequestRetention
                ? requestTimeout
                : MaximumAbandonedRequestRetention;
        ObserveFault(ExpireAbandonedRequestAsync(
            requestId,
            pending,
            retention));
        return true;
    }

    private async Task ExpireAbandonedRequestAsync(
        string requestId,
        PendingRequest pending,
        TimeSpan retention)
    {
        try
        {
            await Task.Delay(retention, _lifetime.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (_lifetime.IsCancellationRequested)
        {
            return;
        }

        if (!pending.TryConsumeAbandoned())
        {
            return;
        }

        _pending.TryRemove(requestId, out _);
        ReleaseAbandonedRequest();
    }

    private void ReleaseAbandonedRequest()
    {
        _ = Interlocked.Decrement(ref _abandonedRequests);
    }

    private void AbortTransport(Exception failure)
    {
        _ = Interlocked.CompareExchange(
            ref _terminalFailure,
            failure,
            null);
        _lifetime.Cancel();
        try
        {
            _stream.Dispose();
        }
        catch
        {
            // The stable transport failure remains authoritative.
        }
    }

    private static void ObserveFault(Task task)
    {
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously
                | TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }

    public Task<ProviderPingResponse> PingAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        SendAsync<object, ProviderPingResponse>(
            ProviderOperation.Ping,
            new { },
            timeout,
            cancellationToken);

    private async Task WriteAsync(
        ProviderEnvelope envelope,
        CancellationToken cancellationToken,
        Action? onWriteStarting = null)
    {
        using var linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetime.Token);
        await _writeGate.WaitAsync(linkedCancellation.Token)
            .ConfigureAwait(false);
        try
        {
            await ProviderFrameCodec.WriteAsync(
                _stream,
                envelope,
                _maximumFrameBytes,
                linkedCancellation.Token,
                onWriteStarting).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReaderLoopAsync(CancellationToken cancellationToken)
    {
        Exception? terminal = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var envelope = await ProviderFrameCodec.ReadAsync(
                    _stream,
                    _maximumFrameBytes,
                    cancellationToken).ConfigureAwait(false);
                if (envelope is null)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_DISCONNECTED",
                        "The provider worker disconnected.");
                }

                if (envelope.Generation != _generation)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_GENERATION_MISMATCH",
                        "A provider message came from another worker generation.");
                }

                if (Volatile.Read(ref _handshakeComplete) == 0
                    && envelope.Kind is not ProviderMessageKind.Hello)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_MESSAGE_UNEXPECTED",
                        "The provider emitted a message before handshake completion.");
                }

                switch (envelope.Kind)
                {
                    case ProviderMessageKind.Hello:
                        _ = ProviderJson.ReadPayload<ProviderHello>(envelope);
                        if (!_hello.TrySetResult(envelope))
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_DUPLICATE_HELLO",
                                "The provider worker emitted more than one hello.");
                        }
                        break;

                    case ProviderMessageKind.Heartbeat:
                        var heartbeat = ProviderJson.ReadPayload<
                            ProviderPingResponse>(envelope);
                        var workerProcessId = Volatile.Read(
                            ref _workerProcessId);
                        if (workerProcessId <= 0
                            || heartbeat.Generation != _generation
                            || heartbeat.WorkerProcessId != workerProcessId)
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_HEARTBEAT_IDENTITY_MISMATCH",
                                "The provider heartbeat identity did not match the active worker generation.");
                        }

                        Volatile.Write(
                            ref _lastHeartbeatUtcTicks,
                            DateTimeOffset.UtcNow.UtcTicks);
                        break;

                    case ProviderMessageKind.Event:
                        var item = ProviderJson.ReadPayload<
                            ProviderObservationSignalEvent>(envelope);
                        ProviderProtocolValidator.ValidateRequestId(
                            item.SessionId);
                        if (item.Signal is null)
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_EVENT_SIGNAL_INVALID",
                                "The provider emitted a null observation signal.");
                        }

                        if (item.DroppedBefore < 0
                            || item.DroppedBefore
                                > ProviderProtocolConstants
                                    .MaximumDroppedObservationSignals)
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_EVENT_DROPPED_COUNT_INVALID",
                                "The provider event dropped-count was outside its bounded range.");
                        }

                        if (item.Signal.Kind is not (
                            UiObservationSignalKind.FocusChanged
                            or UiObservationSignalKind.PropertyChanged
                            or UiObservationSignalKind.StructureChanged
                            or UiObservationSignalKind.WindowClosed))
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_EVENT_SIGNAL_INVALID",
                                "The provider emitted a host-owned or unsupported observation signal.");
                        }

                        if (!_events.TryEnqueue(envelope, item))
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_EVENT_QUEUE_CAPACITY",
                                "The bounded provider observation event queue was exhausted.");
                        }
                        break;

                    case ProviderMessageKind.Response:
                    case ProviderMessageKind.Error:
                        if (!_pending.TryGetValue(
                                envelope.RequestId,
                                out var pending))
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_RESPONSE_UNEXPECTED",
                                "The provider emitted an unknown or duplicate terminal response.");
                        }

                        if (envelope.Operation != pending.Operation)
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_OPERATION_MISMATCH",
                                "The provider response operation did not match the request.");
                        }

                        if (pending.ExpectedObservationSessionId is { }
                                expectedSessionId
                            && envelope.Kind is ProviderMessageKind.Response)
                        {
                            var observation = ProviderJson.ReadPayload<
                                ProviderObservationResponse>(envelope);
                            if (!string.Equals(
                                    observation.SessionId,
                                    expectedSessionId,
                                    StringComparison.Ordinal))
                            {
                                throw new ProviderProtocolException(
                                    "PROVIDER_OBSERVATION_SESSION_MISMATCH",
                                    "The provider observation response belonged to another session.");
                            }

                            if (pending.Operation
                                    is ProviderOperation.StopObservation
                                && observation.Accepted)
                            {
                                _events.RetireSession(expectedSessionId);
                            }
                            else if (pending.Operation
                                    is ProviderOperation.StartObservation
                                && !observation.Accepted)
                            {
                                _events.RemoveSession(expectedSessionId);
                            }
                        }
                        else if (pending.ExpectedObservationSessionId is { }
                                failedSessionId
                            && envelope.Kind is ProviderMessageKind.Error
                            && pending.Operation
                                is ProviderOperation.StartObservation)
                        {
                            _events.RemoveSession(failedSessionId);
                        }

                        if (pending.TryConsumeAbandoned())
                        {
                            _pending.TryRemove(envelope.RequestId, out _);
                            ReleaseAbandonedRequest();
                            break;
                        }

                        if (!pending.TryComplete(envelope))
                        {
                            throw new ProviderProtocolException(
                                "PROVIDER_RESPONSE_UNEXPECTED",
                                "The provider emitted an unknown or duplicate terminal response.");
                        }

                        break;

                    case ProviderMessageKind.Shutdown:
                    case ProviderMessageKind.Ready:
                    case ProviderMessageKind.Request:
                    default:
                        throw new ProviderProtocolException(
                            "PROVIDER_MESSAGE_UNEXPECTED",
                            $"Unexpected provider message kind '{envelope.Kind}'.");
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            terminal = Volatile.Read(ref _terminalFailure);
        }
        catch (Exception ex)
        {
            terminal = Volatile.Read(ref _terminalFailure) ?? ex;
        }
        finally
        {
            var terminalFailure = terminal
                ?? new ProviderProtocolException(
                    "PROVIDER_STOPPED",
                    "The provider client stopped.");
            terminalFailure = Interlocked.CompareExchange(
                ref _terminalFailure,
                terminalFailure,
                null) ?? terminalFailure;
            Volatile.Write(ref _readerTerminated, 1);
            _hello.TrySetException(terminalFailure);
            foreach (var pending in _pending.Values)
            {
                if (pending.TryConsumeAbandoned())
                {
                    ReleaseAbandonedRequest();
                }
                else
                {
                    pending.TryFail(terminalFailure);
                }
            }

            _pending.Clear();

            _events.Complete();
            if (terminal is not null)
            {
                throw terminalFailure;
            }
        }
    }

    private async Task EventDispatchLoopAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var envelope in _events.ReadAllAsync(
                cancellationToken).ConfigureAwait(false))
            {
                var item = ProviderJson.ReadPayload<
                    ProviderObservationSignalEvent>(envelope);
                var terminal = item.Signal.Kind
                    is UiObservationSignalKind.WindowClosed;
                var handlers = EventReceived;
                if (handlers is null)
                {
                    continue;
                }

                var undelivered = false;
                foreach (Func<ProviderEnvelope, ValueTask> handler
                    in handlers.GetInvocationList())
                {
                    if (_quarantinedEventHandlers.TryGetValue(
                            handler,
                            out var quarantined))
                    {
                        if (!quarantined.IsCompleted)
                        {
                            undelivered = true;
                            continue;
                        }

                        _quarantinedEventHandlers.TryRemove(
                            new KeyValuePair<
                                Func<ProviderEnvelope, ValueTask>,
                                Task>(handler, quarantined));
                        ObserveFault(quarantined);
                    }

                    Task? handlerTask = null;
                    try
                    {
                        handlerTask = Task.Run(
                            async () => await handler(envelope)
                                .ConfigureAwait(false),
                            CancellationToken.None);
                        await handlerTask.WaitAsync(
                            TimeSpan.FromSeconds(1),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                        when (cancellationToken.IsCancellationRequested)
                    {
                        if (handlerTask is not null)
                        {
                            ObserveFault(handlerTask);
                        }

                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (handlerTask is not null)
                        {
                            ObserveFault(handlerTask);
                            if (!handlerTask.IsCompleted)
                            {
                                _quarantinedEventHandlers[handler] =
                                    handlerTask;
                            }
                        }

                        if (terminal)
                        {
                            AbortTransport(new ProviderProtocolException(
                                "PROVIDER_EVENT_DELIVERY_FAILED",
                                "A terminal provider observation event could not be delivered.",
                                ex));
                            return;
                        }

                        undelivered = true;
                    }
                }

                if (undelivered
                    && !HandleUndeliveredEvent(item, terminal))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private bool HandleUndeliveredEvent(
        ProviderObservationSignalEvent item,
        bool terminal)
    {
        if (terminal)
        {
            AbortTransport(new ProviderProtocolException(
                "PROVIDER_EVENT_DELIVERY_FAILED",
                "A terminal provider observation event could not be delivered."));
            return false;
        }

        if (_events.RecordUndelivered(item))
        {
            return true;
        }

        AbortTransport(new ProviderProtocolException(
            "PROVIDER_EVENT_DROP_CAPACITY",
            "The bounded per-session provider event drop accounting was exhausted."));
        return false;
    }

    private void ThrowIfTransportTerminated()
    {
        var failure = Volatile.Read(ref _terminalFailure);
        if (Volatile.Read(ref _readerTerminated) == 0
            && failure is null)
        {
            return;
        }

        if (failure is ProviderProtocolException protocol)
        {
            throw new ProviderProtocolException(
                protocol.ErrorCode,
                "The provider transport is already terminated.",
                protocol);
        }

        if (failure is not null)
        {
            throw new ProviderProtocolException(
                "PROVIDER_STOPPED",
                "The provider transport is already terminated.",
                failure);
        }

        throw new ProviderProtocolException(
            "PROVIDER_STOPPED",
            "The provider transport is already terminated.");
    }

    private static void ValidateTimeout(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero
            || timeout > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        _lifetime.Cancel();
        // Closing the transport is the authoritative unblock for pipe reads;
        // cancellation alone is not guaranteed to release every Stream read.
        try
        {
            _stream.Dispose();
        }
        catch
        {
            // Reader and dispatcher teardown remain mandatory and bounded.
        }
        try
        {
            await _reader
                .WaitAsync(
                    TimeSpan.FromSeconds(1),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Supervisor owns terminal classification.
        }

        try
        {
            await _eventDispatcher
                .WaitAsync(
                    TimeSpan.FromSeconds(1),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Event dispatch is best effort during teardown.
        }

        // The write gate and cancellation source are intentionally left for
        // managed collection. Senders that passed the disposed check can still
        // be unwinding here; disposing either primitive would race their
        // Release/token paths and replace the transport failure.
    }

    private sealed class PendingRequest
    {
        private int _completed;

        public PendingRequest(
            ProviderOperation operation,
            string? expectedObservationSessionId)
        {
            Operation = operation;
            ExpectedObservationSessionId = expectedObservationSessionId;
            ObserveFault(Completion.Task);
        }

        public ProviderOperation Operation { get; }
        public string? ExpectedObservationSessionId { get; }
        public TaskCompletionSource<ProviderEnvelope> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool TryComplete(ProviderEnvelope envelope)
        {
            if (Interlocked.CompareExchange(
                    ref _completed,
                    1,
                    0) != 0)
            {
                return false;
            }

            return Completion.TrySetResult(envelope);
        }

        public bool TryFail(Exception exception)
        {
            if (Interlocked.CompareExchange(
                    ref _completed,
                    1,
                    0) != 0)
            {
                return false;
            }

            return Completion.TrySetException(exception);
        }

        public bool TryAbandon() =>
            Interlocked.CompareExchange(
                ref _completed,
                2,
                0) == 0;

        public bool TryConsumeAbandoned() =>
            Interlocked.CompareExchange(
                ref _completed,
                3,
                2) == 2;
    }
}
