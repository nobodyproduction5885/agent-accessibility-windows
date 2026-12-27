using AgentAccess.Core;

namespace AgentAccess.Provider.Supervisor;

internal sealed class ProviderObservationSignalSource :
    IUiObservationSignalSource
{
    private readonly ProviderSupervisor _supervisor;
    private readonly object _lifecycleGate = new();
    private string? _sessionId;
    private Task<long>? _startTask;
    private Task? _stopTask;
    private Task? _disposeTask;
    private bool _terminal;

    public ProviderObservationSignalSource(ProviderSupervisor supervisor)
    {
        _supervisor = supervisor
            ?? throw new ArgumentNullException(nameof(supervisor));
    }

    public Task StartAsync(
        long nativeWindowHandle,
        Func<UiObservationSignal, ValueTask> signalSink,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signalSink);
        lock (_lifecycleGate)
        {
            if (_terminal)
            {
                throw new InvalidOperationException(
                    "The provider observation source is already stopped or disposed.");
            }

            if (_startTask is not null)
            {
                throw new InvalidOperationException(
                    "The provider observation source is already started.");
            }

            _sessionId =
                "provider-observation-" + Guid.NewGuid().ToString("N");
            _startTask = _supervisor.StartObservationAsync(
                _sessionId,
                nativeWindowHandle,
                signalSink,
                cancellationToken);
            return AwaitStartAsync(_startTask);
        }
    }

    public Task StopAsync(
        CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            _terminal = true;
            return GetOrCreateStopTask(cancellationToken);
        }
    }

    private Task GetOrCreateStopTask(
        CancellationToken cancellationToken)
    {
        if (_stopTask is not null
            && !_stopTask.IsCanceled
            && !_stopTask.IsFaulted)
        {
            return _stopTask;
        }

        if (_startTask is null || _sessionId is null)
        {
            _stopTask = Task.CompletedTask;
            return _stopTask;
        }

        // A stop racing an incomplete start owns mandatory cleanup after the
        // provider-side subscription settles. Caller cancellation cannot turn
        // that race into a leaked subscription.
        var cleanupCancellation = _startTask.IsCompleted
            ? cancellationToken
            : CancellationToken.None;
        _stopTask = StopCoreAsync(
            _startTask,
            _sessionId,
            cleanupCancellation);
        return _stopTask;
    }

    private async Task StopCoreAsync(
        Task<long> startTask,
        string sessionId,
        CancellationToken cancellationToken)
    {
        long generation;
        try
        {
            generation = await startTask.ConfigureAwait(false);
        }
        catch
        {
            // A failed/canceled start removes its supervisor registration.
            return;
        }

        await _supervisor.StopObservationAsync(
            sessionId,
            generation,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task AwaitStartAsync(Task<long> startTask)
    {
        _ = await startTask.ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleGate)
        {
            _terminal = true;
            _disposeTask ??= DisposeCoreAsync(
                GetOrCreateStopTask(CancellationToken.None));
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync(Task initialStop)
    {
        try
        {
            await initialStop.ConfigureAwait(false);
            return;
        }
        catch
        {
            // Dispose is mandatory cleanup. Retry a caller-canceled or failed
            // StopAsync once without inheriting the caller's token.
        }

        Task retry;
        lock (_lifecycleGate)
        {
            _stopTask = null;
            retry = GetOrCreateStopTask(CancellationToken.None);
        }

        await retry.ConfigureAwait(false);
    }
}

public sealed class ProviderObservationSignalSourceFactory :
    IUiObservationSignalSourceFactory
{
    private readonly ProviderSupervisor _supervisor;

    public ProviderObservationSignalSourceFactory(
        ProviderSupervisor supervisor)
    {
        _supervisor = supervisor
            ?? throw new ArgumentNullException(nameof(supervisor));
    }

    public IUiObservationSignalSource Create() =>
        new ProviderObservationSignalSource(_supervisor);
}
