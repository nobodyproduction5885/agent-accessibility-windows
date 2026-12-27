using System.Diagnostics;
using System.Threading.Channels;
using AgentAccess.Core;

namespace AgentAccess.Observation;

public sealed class UiObservationSession : IUiObservationSession
{
    private readonly object _gate = new();
    private readonly IUiObservationSignalSource _signalSource;
    private readonly IUiObservationSnapshotSource _snapshotSource;
    private readonly IUiObservationWindowProbe _windowProbe;
    private readonly IUiSnapshotDiffer _differ;
    private readonly UiObservationOptions _options;
    private readonly BoundedObservationJournal _journal;
    private readonly UiObservationMetricsAccumulator _metrics = new();
    private readonly Channel<UiObservationSignal> _signals;
    private readonly LinkedList<UiSnapshot> _snapshots = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _completion = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _signalSourceCleanup = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _startTask;
    private Task? _processor;
    private Task? _stopTask;
    private Task? _signalSourceStopTask;
    private Task<bool>? _signalSourceDisposeTask;
    private int? _boundProcessId;
    private UiObservationSessionState _state = UiObservationSessionState.Starting;
    private DateTimeOffset? _endedAtUtc;
    private string? _latestSnapshotId;
    private string? _terminalErrorCode;
    private string? _terminalMessage;
    private long _unreportedDroppedSignals;
    private int _manualRefreshPending;
    private int _acceptingSignals = 1;
    private int _windowClosedObserved;
    private int _providerGenerationLostObserved;
    private bool _signalSourceCleanupSucceeded;
    private int _disposed;

    public UiObservationSession(
        string id,
        long nativeWindowHandle,
        IUiObservationSignalSource signalSource,
        IUiObservationSnapshotSource snapshotSource,
        IUiObservationWindowProbe windowProbe,
        IUiSnapshotDiffer differ,
        UiObservationOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (nativeWindowHandle <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(nativeWindowHandle));
        }

        Id = id;
        NativeWindowHandle = nativeWindowHandle;
        _signalSource = signalSource ?? throw new ArgumentNullException(nameof(signalSource));
        _snapshotSource = snapshotSource ?? throw new ArgumentNullException(nameof(snapshotSource));
        _windowProbe = windowProbe ?? throw new ArgumentNullException(nameof(windowProbe));
        _differ = differ ?? throw new ArgumentNullException(nameof(differ));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _journal = new BoundedObservationJournal(options.JournalCapacity);
        _signals = Channel.CreateBounded<UiObservationSignal>(new BoundedChannelOptions(options.SignalCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        StartedAtUtc = DateTimeOffset.UtcNow;
    }

    public string Id { get; }
    public long NativeWindowHandle { get; }
    public DateTimeOffset StartedAtUtc { get; }
    public Task Completion => _completion.Task;

    // Logical completion intentionally does not wait for an in-process UIA
    // call that has already exceeded its capture budget. The manager keeps the
    // exact native handle reserved until this physical handler cleanup ends.
    internal Task SignalSourceCleanup => _signalSourceCleanup.Task;

    internal bool SignalSourceCleanupSucceeded
    {
        get
        {
            lock (_gate)
            {
                return _signalSourceCleanupSucceeded;
            }
        }
    }

    public UiObservationSessionStatus Status
    {
        get
        {
            lock (_gate)
            {
                return CreateStatusUnsafe();
            }
        }
    }

    public UiSnapshot? LatestSnapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshots.First?.Value;
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Task start;
        lock (_gate)
        {
            if (_startTask is not null)
            {
                start = _startTask;
            }
            else
            {
                var completion = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _startTask = completion.Task;
                start = _startTask;
                _ = StartCoreAsync(completion, cancellationToken);
            }
        }

        return start.WaitAsync(cancellationToken);
    }

    public bool RequestRefresh()
    {
        return TryEnqueueSignal(
            new UiObservationSignal(
                UiObservationSignalKind.ManualRefresh,
                DateTimeOffset.UtcNow),
            preserveManualRefresh: true);
    }

    public UiObservationEventPage ReadEvents(long afterSequence, int limit) =>
        _journal.Read(Id, afterSequence, limit);

    public async Task<UiObservationEventPage> WaitForEventsAsync(
        long afterSequence,
        int limit,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        await _journal.WaitForAppendAsync(afterSequence, timeout, cancellationToken)
            .ConfigureAwait(false);
        return _journal.Read(Id, afterSequence, limit);
    }

    public UiSnapshot? GetSnapshot(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            return null;
        }

        lock (_gate)
        {
            return _snapshots.FirstOrDefault(snapshot => string.Equals(
                snapshot.Id,
                snapshotId,
                StringComparison.Ordinal));
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task stop;
        lock (_gate)
        {
            if (_stopTask is not null)
            {
                stop = _stopTask;
            }
            else if (IsTerminal(_state))
            {
                stop = Completion;
            }
            else
            {
                var completion = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _stopTask = completion.Task;
                stop = _stopTask;
                _ = StopCoreAsync(completion);
            }
        }

        return stop.WaitAsync(cancellationToken);
    }

    private async Task StartCoreAsync(
        TaskCompletionSource completion,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        try
        {
            AppendEvent(UiObservationEventKind.SessionStarted, []);
            if (!IsTargetAvailable())
            {
                TransitionTerminal(
                    UiObservationSessionState.WindowLost,
                    "WINDOW_UNAVAILABLE",
                    "The observed window is no longer available.",
                    UiObservationEventKind.WindowLost,
                    []);
                _ = StopSignalSourceSafelyAsync();
                CompleteTerminal();
                completion.TrySetResult();
                return;
            }

            await _signalSource.StartAsync(
                NativeWindowHandle,
                signal =>
                {
                    EnqueueProviderSignal(signal);
                    return ValueTask.CompletedTask;
                },
                linked.Token).ConfigureAwait(false);

            if (HasObservedProviderGenerationLoss())
            {
                TransitionProviderGenerationLost();
                _ = StopSignalSourceSafelyAsync();
                CompleteTerminal();
                completion.TrySetResult();
                return;
            }

            await CaptureAndRecordAsync(
                [UiObservationSignalKind.InitialCapture],
                linked.Token).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            if (_lifetime.IsCancellationRequested)
            {
                _ = StopSignalSourceSafelyAsync();
                CompleteTerminal();
                completion.TrySetResult();
                return;
            }

            if (Status.IsTerminal)
            {
                _ = StopSignalSourceSafelyAsync();
                CompleteTerminal();
                completion.TrySetResult();
                return;
            }

            lock (_gate)
            {
                if (_state == UiObservationSessionState.Starting)
                {
                    _state = UiObservationSessionState.Running;
                    _processor = ProcessSignalsAsync(_lifetime.Token);
                }
            }

            completion.TrySetResult();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TransitionTerminal(
                UiObservationSessionState.Stopped,
                "START_CANCELED",
                "Observation startup was canceled.",
                UiObservationEventKind.SessionStopped,
                []);
            _ = StopSignalSourceSafelyAsync();
            CompleteTerminal();
            completion.TrySetCanceled(cancellationToken);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            _ = StopSignalSourceSafelyAsync();
            CompleteTerminal();
            completion.TrySetResult();
        }
        catch (UiObservationWindowUnavailableException)
        {
            TransitionTerminal(
                UiObservationSessionState.WindowLost,
                "WINDOW_UNAVAILABLE",
                "The observed window is no longer available.",
                UiObservationEventKind.WindowLost,
                []);
            _ = StopSignalSourceSafelyAsync();
            CompleteTerminal();
            completion.TrySetResult();
        }
        catch
        {
            if (_lifetime.IsCancellationRequested)
            {
                _ = StopSignalSourceSafelyAsync();
                CompleteTerminal();
                completion.TrySetResult();
                return;
            }

            if (HasObservedProviderGenerationLoss())
            {
                TransitionProviderGenerationLost();
                _ = StopSignalSourceSafelyAsync();
                CompleteTerminal();
                completion.TrySetResult();
                return;
            }

            if (!IsTargetAvailable())
            {
                TransitionTerminal(
                    UiObservationSessionState.WindowLost,
                    "WINDOW_UNAVAILABLE",
                    "The observed window is no longer available.",
                    UiObservationEventKind.WindowLost,
                    []);
                _ = StopSignalSourceSafelyAsync();
                CompleteTerminal();
                completion.TrySetResult();
                return;
            }

            TransitionTerminal(
                UiObservationSessionState.Faulted,
                "SIGNAL_SUBSCRIPTION_FAILED",
                "The observation signal subscription could not be started.",
                UiObservationEventKind.SessionFaulted,
                []);
            _ = StopSignalSourceSafelyAsync();
            CompleteTerminal();
            completion.TrySetResult();
        }
    }

    private async Task StopCoreAsync(TaskCompletionSource completion)
    {
        try
        {
            Task? processor;
            lock (_gate)
            {
                if (IsTerminal(_state))
                {
                    completion.TrySetResult();
                    return;
                }

                _state = UiObservationSessionState.Stopping;
                Volatile.Write(ref _acceptingSignals, 0);
                processor = _processor;
            }

            AppendEvent(UiObservationEventKind.SessionStopping, []);
            _lifetime.Cancel();
            _signals.Writer.TryComplete();
            _ = StopSignalSourceSafelyAsync();

            if (processor is not null)
            {
                await processor.ConfigureAwait(false);
            }

            lock (_gate)
            {
                if (_state == UiObservationSessionState.Stopping)
                {
                    _state = UiObservationSessionState.Stopped;
                    _endedAtUtc = DateTimeOffset.UtcNow;
                    FlushDroppedSignalEvidenceUnsafe([]);
                    // A terminal status is only externally visible after its
                    // corresponding journal event is readable.
                    AppendEventUnsafe(UiObservationEventKind.SessionStopped, []);
                }
            }

            CompleteTerminal();
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private bool TryEnqueueSignal(
        UiObservationSignal signal,
        bool preserveManualRefresh = false)
    {
        var accepted = false;
        var written = false;
        lock (_gate)
        {
            if (_state is UiObservationSessionState.Starting or UiObservationSessionState.Running)
            {
                accepted = true;
                written = _signals.Writer.TryWrite(signal);
            }
        }

        if (accepted && !written)
        {
            _metrics.RecordDroppedSignal();
            Interlocked.Increment(ref _unreportedDroppedSignals);
            if (preserveManualRefresh)
            {
                Interlocked.Exchange(ref _manualRefreshPending, 1);
            }
        }

        // A bounded channel can deliberately drop a compact provider signal.
        // A manual refresh records one coalesced pending marker so an accepted
        // API request still produces the next bounded recapture.
        return accepted;
    }

    private void EnqueueProviderSignal(UiObservationSignal signal)
    {
        if (signal.DroppedBefore > 0
            && Volatile.Read(ref _acceptingSignals) != 0)
        {
            _metrics.RecordDroppedSignals(signal.DroppedBefore);
            Interlocked.Add(
                ref _unreportedDroppedSignals,
                signal.DroppedBefore);
        }

        // Generation loss is terminal and cannot depend on acquiring the
        // lifecycle gate or finding room in the coalescible signal queue. The
        // marker makes every capture and processing path fail closed, while a
        // best-effort channel write wakes an otherwise idle processor. If the
        // channel is full, existing queued work will observe the marker before
        // starting another capture.
        if (signal.Kind == UiObservationSignalKind.ProviderGenerationLost)
        {
            Interlocked.Exchange(
                ref _providerGenerationLostObserved,
                1);
            if (Volatile.Read(ref _acceptingSignals) == 0)
            {
                return;
            }

            if (!_signals.Writer.TryWrite(signal))
            {
                RecordDroppedProviderSignal();
            }

            return;
        }

        // Keep an atomic close marker even when a provider callback cannot take
        // the lifecycle gate. WindowClosed is terminal, unlike an ordinary
        // coalescible property signal, and must not be lost behind capture task
        // creation just to keep UIA callbacks nonblocking.
        if (signal.Kind == UiObservationSignalKind.WindowClosed)
        {
            Interlocked.Exchange(ref _windowClosedObserved, 1);
        }

        if (Volatile.Read(ref _acceptingSignals) == 0)
        {
            return;
        }

        if (!Monitor.TryEnter(_gate))
        {
            RecordDroppedProviderSignal();
            return;
        }

        try
        {
            if (_state is not (UiObservationSessionState.Starting or UiObservationSessionState.Running))
            {
                return;
            }

            if (!_signals.Writer.TryWrite(signal))
            {
                RecordDroppedProviderSignal();
            }
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private void RecordDroppedProviderSignal()
    {
        _metrics.RecordDroppedSignal();
        Interlocked.Increment(ref _unreportedDroppedSignals);
    }

    private async Task ProcessSignalsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _signals.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!_signals.Reader.TryRead(out var first))
                {
                    continue;
                }

                var batch = new List<UiObservationSignal> { first };
                await Task.Delay(_options.DebounceDelay, cancellationToken).ConfigureAwait(false);
                // Never turn a bounded producer channel into an unbounded local
                // batch. Leave the remainder queued for the next debounce/capture
                // cycle so sustained callbacks cannot defer recapture forever.
                while (batch.Count < _options.SignalCapacity
                    && _signals.Reader.TryRead(out var additional))
                {
                    batch.Add(additional);
                }

                if (Interlocked.Exchange(ref _manualRefreshPending, 0) != 0)
                {
                    batch.Add(new UiObservationSignal(
                        UiObservationSignalKind.ManualRefresh,
                        DateTimeOffset.UtcNow));
                }

                _metrics.RecordSignals(batch.Count);
                var kinds = batch
                    .Select(signal => signal.Kind)
                    .Distinct()
                    .Order()
                    .ToArray();
                FlushDroppedSignalEvidence(kinds);

                AppendEvent(UiObservationEventKind.SignalBatchReceived, kinds);

                if (kinds.Contains(
                        UiObservationSignalKind.ProviderGenerationLost)
                    || HasObservedProviderGenerationLoss())
                {
                    TransitionProviderGenerationLost();
                    break;
                }

                if (kinds.Contains(UiObservationSignalKind.WindowClosed)
                    || HasObservedWindowClose()
                    || !IsTargetAvailable())
                {
                    TransitionWindowLost(kinds);
                    break;
                }

                await CaptureAndRecordAsync(kinds, cancellationToken).ConfigureAwait(false);
                if (Status.IsTerminal)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cooperative stop is expected.
        }
        catch
        {
            TransitionTerminal(
                UiObservationSessionState.Faulted,
                "OBSERVATION_PROCESSOR_FAILED",
                "The observation session stopped after an internal processing failure.",
                UiObservationEventKind.SessionFaulted,
                []);
        }
        finally
        {
            _ = StopSignalSourceSafelyAsync();
            CompleteTerminal();
        }
    }

    private async Task CaptureAndRecordAsync(
        IReadOnlyList<UiObservationSignalKind> signals,
        CancellationToken cancellationToken)
    {
        if (HasObservedProviderGenerationLoss())
        {
            TransitionProviderGenerationLost();
            return;
        }

        if (HasObservedWindowClose() || !IsTargetAvailable())
        {
            TransitionWindowLost(signals);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        Task<UiSnapshot> captureTask;
        try
        {
            lock (_gate)
            {
                if (_state is not (UiObservationSessionState.Starting or UiObservationSessionState.Running))
                {
                    return;
                }

                // Holding the lifecycle gate through task creation establishes
                // a capture lease before StopAsync can commit Stopping. This
                // prevents new provider work from being scheduled after stop.
                _metrics.RecordCaptureStarted();
                AppendEvent(UiObservationEventKind.CaptureStarted, signals);
                captureTask = _snapshotSource.CaptureObservationWindowAsync(
                    NativeWindowHandle,
                    _options.CaptureBounds,
                    cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stopwatch.Stop();
            RecordCaptureFailure(signals, stopwatch.Elapsed.TotalMilliseconds);
            return;
        }

        var budgetTask = Task.Delay(_options.CaptureTimeout, cancellationToken);
        var completed = await Task.WhenAny(captureTask, budgetTask).ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested)
        {
            _ = ObserveLateCaptureAsync(captureTask);
            return;
        }

        if (HasObservedProviderGenerationLoss())
        {
            stopwatch.Stop();
            _ = ObserveLateCaptureAsync(captureTask);
            TransitionProviderGenerationLost();
            return;
        }

        if (completed != captureTask)
        {
            stopwatch.Stop();
            _metrics.RecordCaptureTimeout(stopwatch.Elapsed.TotalMilliseconds);
            AppendEvent(
                UiObservationEventKind.CaptureTimedOut,
                signals,
                errorCode: "CAPTURE_TIMEOUT",
                message: "The provider capture exceeded its configured time budget.");

            _ = ObserveLateCaptureAsync(captureTask);
            TransitionTerminal(
                UiObservationSessionState.Faulted,
                "CAPTURE_TIMEOUT",
                "The observation session stopped after a provider capture timed out.",
                UiObservationEventKind.SessionFaulted,
                signals);
            return;
        }

        try
        {
            var snapshot = await captureTask.ConfigureAwait(false);
            stopwatch.Stop();
            if (HasObservedProviderGenerationLoss())
            {
                TransitionProviderGenerationLost();
                return;
            }

            if (HasObservedWindowClose() || !IsTargetAvailable())
            {
                TransitionWindowLost(signals);
                return;
            }

            if (!SnapshotMatchesBoundTarget(snapshot))
            {
                _metrics.RecordCaptureFailure(stopwatch.Elapsed.TotalMilliseconds);
                TransitionTerminal(
                    UiObservationSessionState.Faulted,
                    "SNAPSHOT_WINDOW_MISMATCH",
                    "The provider returned a snapshot for a different window identity.",
                    UiObservationEventKind.SessionFaulted,
                    signals);
                return;
            }

            UiSnapshotDiff diff;
            lock (_gate)
            {
                if (_state is not (UiObservationSessionState.Starting or UiObservationSessionState.Running))
                {
                    return;
                }

                var previous = _snapshots.First?.Value;
                diff = _differ.Diff(previous, snapshot);
                _snapshots.AddFirst(snapshot);
                while (_snapshots.Count > _options.SnapshotCapacity)
                {
                    _snapshots.RemoveLast();
                }

                _latestSnapshotId = snapshot.Id;
            }

            _metrics.RecordCaptureSucceeded(
                stopwatch.Elapsed.TotalMilliseconds,
                snapshot.Elements.Count,
                snapshot.Truncated);
            AppendEvent(
                diff.HasChanges
                    ? UiObservationEventKind.SnapshotCaptured
                    : UiObservationEventKind.SnapshotUnchanged,
                signals,
                snapshot.Id,
                UiObservationChangeSummary.FromDiff(diff));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stop controls the terminal state; an in-flight provider task is observed by its caller.
        }
        catch
        {
            stopwatch.Stop();
            RecordCaptureFailure(signals, stopwatch.Elapsed.TotalMilliseconds);
        }
    }

    private bool SnapshotMatchesBoundTarget(UiSnapshot snapshot)
    {
        lock (_gate)
        {
            if (snapshot.Window.NativeWindowHandle != NativeWindowHandle)
            {
                return false;
            }

            if (_boundProcessId is null)
            {
                _boundProcessId = snapshot.Window.ProcessId;
                return true;
            }

            return snapshot.Window.ProcessId == _boundProcessId.Value;
        }
    }

    private async Task ObserveLateCaptureAsync(Task<UiSnapshot> captureTask)
    {
        try
        {
            _ = await captureTask.ConfigureAwait(false);
        }
        catch
        {
            // The timeout is already the public outcome. Observe the late provider fault
            // so it cannot surface unobserved, without publishing provider detail.
        }
    }

    private void RecordCaptureFailure(
        IReadOnlyList<UiObservationSignalKind> signals,
        double durationMs)
    {
        if (HasObservedProviderGenerationLoss())
        {
            TransitionProviderGenerationLost();
            return;
        }

        if (HasObservedWindowClose() || !IsTargetAvailable())
        {
            TransitionWindowLost(signals);
            return;
        }

        var failures = _metrics.RecordCaptureFailure(durationMs);
        AppendEvent(
            UiObservationEventKind.CaptureFailed,
            signals,
            errorCode: "CAPTURE_FAILED",
            message: "The UI Automation provider capture failed.");
        if (failures >= _options.MaxConsecutiveFailures)
        {
            TransitionTerminal(
                UiObservationSessionState.Faulted,
                "CAPTURE_FAILURE_LIMIT",
                "The observation session exceeded its capture failure limit.",
                UiObservationEventKind.SessionFaulted,
                signals);
        }
    }

    private bool IsTargetAvailable()
    {
        try
        {
            return _windowProbe.IsWindowAlive(NativeWindowHandle);
        }
        catch
        {
            return false;
        }
    }

    private bool HasObservedWindowClose() =>
        Volatile.Read(ref _windowClosedObserved) != 0;

    private bool HasObservedProviderGenerationLoss() =>
        Volatile.Read(ref _providerGenerationLostObserved) != 0;

    private void TransitionProviderGenerationLost() =>
        TransitionTerminal(
            UiObservationSessionState.Faulted,
            "PROVIDER_GENERATION_LOST",
            "The isolated provider generation ended. Start a new observation after provider recovery.",
            UiObservationEventKind.ProviderGenerationLost,
            [UiObservationSignalKind.ProviderGenerationLost]);

    private void TransitionWindowLost(IReadOnlyList<UiObservationSignalKind> signals) =>
        TransitionTerminal(
            UiObservationSessionState.WindowLost,
            HasObservedWindowClose() ? "WINDOW_CLOSED" : "WINDOW_UNAVAILABLE",
            "The observed window is no longer available.",
            UiObservationEventKind.WindowLost,
            signals);

    private UiObservationEvent AppendEvent(
        UiObservationEventKind kind,
        IReadOnlyList<UiObservationSignalKind> signals,
        string? snapshotId = null,
        UiObservationChangeSummary? changes = null,
        string? errorCode = null,
        string? message = null)
    {
        lock (_gate)
        {
            return AppendEventUnsafe(
                kind,
                signals,
                snapshotId,
                changes,
                errorCode,
                message);
        }
    }

    private UiObservationEvent AppendEventUnsafe(
        UiObservationEventKind kind,
        IReadOnlyList<UiObservationSignalKind> signals,
        string? snapshotId = null,
        UiObservationChangeSummary? changes = null,
        string? errorCode = null,
        string? message = null)
    {
        return _journal.Append(sequence => new UiObservationEvent(
            sequence,
            Id,
            DateTimeOffset.UtcNow,
            kind,
            _state,
            signals,
            snapshotId,
            changes,
            _metrics.Snapshot(),
            errorCode,
            message));
    }

    private void TransitionTerminal(
        UiObservationSessionState state,
        string errorCode,
        string message,
        UiObservationEventKind eventKind,
        IReadOnlyList<UiObservationSignalKind> signals)
    {
        lock (_gate)
        {
            if (IsTerminal(_state) || _state == UiObservationSessionState.Stopping)
            {
                return;
            }

            _state = state;
            Volatile.Write(ref _acceptingSignals, 0);
            _endedAtUtc = DateTimeOffset.UtcNow;
            _terminalErrorCode = errorCode;
            _terminalMessage = message;
            FlushDroppedSignalEvidenceUnsafe(signals);
            // Preserve terminal stream delivery: status readers cannot see a
            // terminal state until its retained terminal event is available.
            AppendEventUnsafe(eventKind, signals, errorCode: errorCode, message: message);
        }

        _lifetime.Cancel();
        _signals.Writer.TryComplete();
    }

    private void FlushDroppedSignalEvidence(
        IReadOnlyList<UiObservationSignalKind> signals)
    {
        lock (_gate)
        {
            FlushDroppedSignalEvidenceUnsafe(signals);
        }
    }

    private void FlushDroppedSignalEvidenceUnsafe(
        IReadOnlyList<UiObservationSignalKind> signals)
    {
        var dropped = Interlocked.Exchange(
            ref _unreportedDroppedSignals,
            0);
        if (dropped <= 0)
        {
            return;
        }

        AppendEventUnsafe(
            UiObservationEventKind.SignalsDropped,
            signals,
            errorCode: "SIGNAL_BUFFER_FULL",
            message: "One or more observation signals were dropped because the bounded buffer was full.");
    }

    private UiObservationSessionStatus CreateStatusUnsafe() => new(
        Id,
        NativeWindowHandle,
        StartedAtUtc,
        _endedAtUtc,
        _state,
        _latestSnapshotId,
        _snapshots.Count,
        _journal.EarliestAvailableSequence,
        _journal.LatestSequence,
        _metrics.Snapshot(),
        _terminalErrorCode,
        _terminalMessage);

    private Task StopSignalSourceSafelyAsync()
    {
        lock (_gate)
        {
            _signalSourceStopTask ??= StopSignalSourceCoreAsync();
            return _signalSourceStopTask;
        }
    }

    private async Task StopSignalSourceCoreAsync()
    {
        var succeeded = false;
        try
        {
            await _signalSource.StopAsync(CancellationToken.None).ConfigureAwait(false);
            succeeded = true;
        }
        catch
        {
            // Stop failure leaves callback removal uncertain. Disposal is the
            // mandatory fallback; only a successful fallback may release the
            // exact-window reservation.
            succeeded = await DisposeSignalSourceSafelyAsync().ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _signalSourceCleanupSucceeded = succeeded;
            }

            _signalSourceCleanup.TrySetResult();
        }
    }

    private Task<bool> DisposeSignalSourceSafelyAsync()
    {
        lock (_gate)
        {
            _signalSourceDisposeTask ??= DisposeSignalSourceCoreAsync();
            return _signalSourceDisposeTask;
        }
    }

    private async Task<bool> DisposeSignalSourceCoreAsync()
    {
        try
        {
            await _signalSource.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void CompleteTerminal()
    {
        if (Status.IsTerminal)
        {
            _completion.TrySetResult();
        }
    }

    private static bool IsTerminal(UiObservationSessionState state) =>
        state is UiObservationSessionState.Stopped
            or UiObservationSessionState.WindowLost
            or UiObservationSessionState.Faulted;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                _ = await DisposeSignalSourceSafelyAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifetime.Dispose();
            }
        }
    }
}
