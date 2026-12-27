namespace AgentAccess.Core;

public interface IUiObservationSnapshotSource
{
    Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default);

    Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        UiCaptureBounds bounds,
        CancellationToken cancellationToken = default) =>
        CaptureObservationWindowAsync(
            nativeWindowHandle,
            cancellationToken);
}

public interface IUiObservationSignalSource : IAsyncDisposable
{
    Task StartAsync(
        long nativeWindowHandle,
        Func<UiObservationSignal, ValueTask> signalSink,
        CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}

public interface IUiObservationSignalSourceFactory
{
    IUiObservationSignalSource Create();
}

public interface IUiObservationWindowProbe
{
    bool IsWindowAlive(long nativeWindowHandle);
}

public interface IUiObservationSession : IAsyncDisposable
{
    UiObservationSessionStatus Status { get; }
    UiSnapshot? LatestSnapshot { get; }
    Task Completion { get; }

    Task StartAsync(CancellationToken cancellationToken = default);
    bool RequestRefresh();
    Task StopAsync(CancellationToken cancellationToken = default);
    UiObservationEventPage ReadEvents(long afterSequence, int limit);
    Task<UiObservationEventPage> WaitForEventsAsync(
        long afterSequence,
        int limit,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
    UiSnapshot? GetSnapshot(string snapshotId);
}

public interface IUiObservationSessionManager : IAsyncDisposable
{
    Task<UiObservationSessionStatus> StartAsync(
        UiObservationStartRequest request,
        CancellationToken cancellationToken = default);

    IReadOnlyList<UiObservationSessionStatus> List();
    UiObservationSessionStatus? GetStatus(string sessionId);
    UiSnapshot? GetLatestSnapshot(string sessionId);
    UiSnapshot? GetSnapshot(string sessionId, string snapshotId);
    UiObservationEventPage ReadEvents(string sessionId, long afterSequence, int limit);
    Task<UiObservationEventPage> WaitForEventsAsync(
        string sessionId,
        long afterSequence,
        int limit,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
    bool RequestRefresh(string sessionId);
    Task<UiObservationSessionStatus?> StopAsync(
        string sessionId,
        CancellationToken cancellationToken = default);
}
