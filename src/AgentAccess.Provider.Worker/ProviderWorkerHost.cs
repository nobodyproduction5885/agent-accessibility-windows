using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Windows;

namespace AgentAccess.Provider.Worker;

internal sealed partial class ProviderWorkerHost : IAsyncDisposable
{
    private readonly ProviderWorkerOptions _options;
    private readonly NamedPipeClientStream _pipe;
    private readonly UiaOperationExecutor _executor = new();
    private readonly UiaElementRegistry _registry = new();
    private readonly UiaActionBroker _broker;
    private readonly ActionWorkerClient _actionWorker = new();
    private readonly UiaObservationWindowProbe _windowProbe = new();
    private readonly ConcurrentDictionary<
        string,
        UiaObservationSignalSource> _observations =
        new(StringComparer.Ordinal);
    private readonly ProviderObservationEventQueue _eventQueue;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private string? _registryToken;
    private int _disposed;

    public ProviderWorkerHost(ProviderWorkerOptions options)
    {
        _options = options
            ?? throw new ArgumentNullException(nameof(options));
        _pipe = new NamedPipeClientStream(
            ".",
            options.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        _broker = new UiaActionBroker(_registry, _executor);
        _eventQueue = new ProviderObservationEventQueue(1024);
    }

    public async Task RunAsync()
    {
        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetime.Token);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        await _pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);

        var eventWriter = Task.CompletedTask;
        var heartbeat = Task.CompletedTask;
        var parentMonitor = MonitorParentAsync(_lifetime.Token);
        try
        {
            await SendHelloAsync(_lifetime.Token).ConfigureAwait(false);
            await ReceiveReadyAsync(_lifetime.Token).ConfigureAwait(false);
            eventWriter = WriteEventsAsync(_lifetime.Token);
            heartbeat = HeartbeatAsync(_lifetime.Token);

            while (!_lifetime.IsCancellationRequested)
            {
                var envelope = await ProviderFrameCodec.ReadAsync(
                    _pipe,
                    _options.MaximumFrameBytes,
                    _lifetime.Token).ConfigureAwait(false);
                if (envelope is null)
                {
                    break;
                }

                if (envelope.Generation != _options.Generation)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_GENERATION_MISMATCH",
                        "Host request belongs to another worker generation.");
                }

                if (envelope.Kind != ProviderMessageKind.Request)
                {
                    throw new ProviderProtocolException(
                        "PROVIDER_MESSAGE_UNEXPECTED",
                        "The worker accepts provider request messages only after handshake.");
                }

                ProviderEnvelope response;
                try
                {
                    response = await DispatchAsync(
                        envelope,
                        _lifetime.Token).ConfigureAwait(false);
                }
                catch (ProviderProtocolException ex)
                {
                    response = ProviderEnvelope.Error(
                        envelope.RequestId,
                        _options.Generation,
                        envelope.Operation,
                        ex.ErrorCode,
                        ex.Message);
                }
                catch (OperationCanceledException)
                    when (_lifetime.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    response = ProviderEnvelope.Error(
                        envelope.RequestId,
                        _options.Generation,
                        envelope.Operation,
                        "PROVIDER_OPERATION_FAILED",
                        "The provider operation failed inside the isolated worker.");
                }

                await WriteAsync(response, _lifetime.Token)
                    .ConfigureAwait(false);
                if (envelope.Operation == ProviderOperation.Shutdown)
                {
                    break;
                }
            }
        }
        finally
        {
            _lifetime.Cancel();
            _eventQueue.Complete();
            await StopObservationsAsync().ConfigureAwait(false);
            await ObserveShutdownTaskAsync(eventWriter).ConfigureAwait(false);
            await ObserveShutdownTaskAsync(heartbeat).ConfigureAwait(false);
            await ObserveShutdownTaskAsync(parentMonitor).ConfigureAwait(false);
        }
    }

    private UiaSnapshotSource CreateSource(
        ProviderCaptureRequest request) =>
        new(
            _registry,
            _executor,
            new UiaSnapshotOptions(
                request.MaxDepth,
                request.MaxElements,
                request.MaxValueLength));

    private async Task SendHelloAsync(CancellationToken cancellationToken)
    {
        var requestId = ProviderRequestId.New();
        var hello = ProviderEnvelope.Create(
            ProviderMessageKind.Hello,
            requestId,
            _options.Generation,
            ProviderOperation.None,
            new ProviderHello(
                _options.Nonce,
                Environment.ProcessId,
                _options.ParentProcessId,
                AgentAccessVersion.Product,
                ProviderProtocolConstants.SchemaVersion),
            _options.Nonce);
        await WriteAsync(hello, cancellationToken).ConfigureAwait(false);
    }

    private async Task ReceiveReadyAsync(CancellationToken cancellationToken)
    {
        var readyEnvelope = await ProviderFrameCodec.ReadAsync(
            _pipe,
            _options.MaximumFrameBytes,
            cancellationToken).WaitAsync(
                TimeSpan.FromSeconds(10),
                cancellationToken).ConfigureAwait(false)
            ?? throw new ProviderProtocolException(
                "PROVIDER_HANDSHAKE_DISCONNECTED",
                "Supervisor disconnected during provider handshake.");
        if (readyEnvelope.Kind != ProviderMessageKind.Ready
            || readyEnvelope.Generation != _options.Generation
            || !string.Equals(
                readyEnvelope.Nonce,
                _options.Nonce,
                StringComparison.Ordinal))
        {
            throw new ProviderProtocolException(
                "PROVIDER_READY_INVALID",
                "Supervisor ready message did not match startup identity.");
        }

        var ready = ProviderJson.ReadPayload<ProviderReady>(readyEnvelope);
        if (!string.Equals(
                ready.Nonce,
                _options.Nonce,
                StringComparison.Ordinal)
            || !string.Equals(
                ready.ProtocolVersion,
                ProviderProtocolConstants.SchemaVersion,
                StringComparison.Ordinal))
        {
            throw new ProviderProtocolException(
                "PROVIDER_READY_REJECTED",
                "Supervisor nonce or protocol version did not match.");
        }

        ValidateReadyIdentity(ready, _options.ParentProcessId);
    }

    private static void ValidateReadyIdentity(
        ProviderReady ready,
        int expectedSupervisorProcessId)
    {
        if (ready.SupervisorProcessId != expectedSupervisorProcessId)
        {
            throw new ProviderProtocolException(
                "PROVIDER_HANDSHAKE_IDENTITY_PARENT_MISMATCH",
                "Supervisor process identity did not match the configured provider parent.");
        }

        if (!string.Equals(
                ready.ProductVersion,
                AgentAccessVersion.Product,
                StringComparison.Ordinal))
        {
            throw new ProviderProtocolException(
                "PROVIDER_HANDSHAKE_IDENTITY_PRODUCT_MISMATCH",
                "Supervisor product version did not match the provider package.");
        }
    }

    private async Task WriteAsync(
        ProviderEnvelope envelope,
        CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ProviderFrameCodec.WriteAsync(
                _pipe,
                envelope,
                _options.MaximumFrameBytes,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task WriteEventsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in _eventQueue.ReadAllAsync(
                cancellationToken).ConfigureAwait(false))
            {
                await WriteAsync(item, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch
        {
            _lifetime.Cancel();
            throw;
        }
    }

    private async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(
                    _options.HeartbeatInterval,
                    cancellationToken).ConfigureAwait(false);
                var heartbeat = ProviderEnvelope.Create(
                    ProviderMessageKind.Heartbeat,
                    ProviderRequestId.New(),
                    _options.Generation,
                    ProviderOperation.Ping,
                    new ProviderPingResponse(
                        DateTimeOffset.UtcNow,
                        Environment.ProcessId,
                        _options.Generation,
                        _observations.Count));
                await WriteAsync(heartbeat, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch
        {
            _lifetime.Cancel();
        }
    }

    private async Task MonitorParentAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var parent = Process.GetProcessById(
                _options.ParentProcessId);
            while (!cancellationToken.IsCancellationRequested)
            {
                if (parent.HasExited)
                {
                    _lifetime.Cancel();
                    return;
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(1),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch
        {
            _lifetime.Cancel();
        }
    }

    private async Task StopObservationsAsync()
    {
        foreach (var pair in _observations.ToArray())
        {
            if (_observations.TryRemove(pair.Key, out var source))
            {
                try
                {
                    await source.StopAsync(CancellationToken.None)
                        .ConfigureAwait(false);
                    await source.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Process termination remains the final provider cleanup.
                }
                finally
                {
                    _eventQueue.RemoveSession(pair.Key);
                }
            }
        }
    }

    private static async Task ObserveShutdownTaskAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // The pipe or process boundary already owns terminal status.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifetime.Cancel();
        await StopObservationsAsync().ConfigureAwait(false);
        _registry.Invalidate();
        _executor.Dispose();
        _pipe.Dispose();
        _writeGate.Dispose();
        _lifetime.Dispose();
    }
}
