using AgentAccess.Core;

namespace AgentAccess.Observation;

public sealed class UiObservationSessionManager : IUiObservationSessionManager
{
    private readonly object _gate = new();
    private readonly Dictionary<string, UiObservationSession> _sessions =
        new(StringComparer.Ordinal);
    private readonly IUiObservationSnapshotSource _snapshotSource;
    private readonly IUiObservationSignalSourceFactory _signalSourceFactory;
    private readonly IUiObservationWindowProbe _windowProbe;
    private readonly IUiSnapshotDiffer _differ;
    private readonly UiObservationManagerOptions _options;
    private int _disposed;

    public UiObservationSessionManager(
        IUiObservationSnapshotSource snapshotSource,
        IUiObservationSignalSourceFactory signalSourceFactory,
        IUiObservationWindowProbe windowProbe,
        IUiSnapshotDiffer differ,
        UiObservationManagerOptions? options = null)
    {
        _snapshotSource = snapshotSource ?? throw new ArgumentNullException(nameof(snapshotSource));
        _signalSourceFactory = signalSourceFactory
            ?? throw new ArgumentNullException(nameof(signalSourceFactory));
        _windowProbe = windowProbe ?? throw new ArgumentNullException(nameof(windowProbe));
        _differ = differ ?? throw new ArgumentNullException(nameof(differ));
        _options = options ?? new UiObservationManagerOptions();
    }

    public async Task<UiObservationSessionStatus> StartAsync(
        UiObservationStartRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var sessionOptions = UiObservationOptions.Validate(request);
        if (!IsWindowAlive(request.NativeWindowHandle))
        {
            throw new UiObservationWindowUnavailableException(
                "The requested observation window is not available.");
        }

        var signalSource = _signalSourceFactory.Create()
            ?? throw new InvalidOperationException("The observation signal source factory returned null.");
        UiObservationSession? session = null;
        List<UiObservationSession>? pruned = null;
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                pruned = PruneTerminalSessionsUnsafe(DateTimeOffset.UtcNow);
                var reserved = _sessions.Values
                    .Where(IsHandleReserved)
                    .ToArray();
                if (reserved.Length >= _options.SafeMaximumSessions)
                {
                    throw new UiObservationConflictException(
                        "OBSERVATION_SESSION_LIMIT",
                        "The maximum number of active or cleanup-reserved observation sessions has been reached.");
                }

                if (_sessions.Values.Any(existing =>
                        existing.NativeWindowHandle == request.NativeWindowHandle
                        && IsHandleReserved(existing)))
                {
                    throw new UiObservationConflictException(
                        "OBSERVATION_WINDOW_CONFLICT",
                        "An active observation session already targets this exact window handle.");
                }

                session = new UiObservationSession(
                    $"obs_{Guid.NewGuid():N}",
                    request.NativeWindowHandle,
                    signalSource,
                    _snapshotSource,
                    _windowProbe,
                    _differ,
                    sessionOptions);
                _sessions.Add(session.Id, session);
            }

            DisposeSessionsQuietly(pruned);
            await session.StartAsync(cancellationToken).ConfigureAwait(false);
            return session.Status;
        }
        catch
        {
            DisposeSessionsQuietly(pruned);
            if (session is not null)
            {
                await DisposeSessionQuietlyAsync(session).ConfigureAwait(false);
                lock (_gate)
                {
                    if (!IsHandleReserved(session))
                    {
                        _sessions.Remove(session.Id);
                    }
                }
            }
            else
            {
                await DisposeSignalSourceQuietlyAsync(signalSource).ConfigureAwait(false);
            }

            throw;
        }
    }

    public IReadOnlyList<UiObservationSessionStatus> List()
    {
        List<UiObservationSession>? pruned;
        UiObservationSessionStatus[] statuses;
        lock (_gate)
        {
            pruned = PruneTerminalSessionsUnsafe(DateTimeOffset.UtcNow);
            statuses = _sessions.Values
                .Select(session => session.Status)
                .OrderByDescending(status => status.StartedAtUtc)
                .ToArray();
        }

        DisposeSessionsQuietly(pruned);
        return statuses;
    }

    public UiObservationSessionStatus? GetStatus(string sessionId) =>
        GetSession(sessionId)?.Status;

    public UiSnapshot? GetLatestSnapshot(string sessionId) =>
        GetSession(sessionId)?.LatestSnapshot;

    public UiSnapshot? GetSnapshot(string sessionId, string snapshotId) =>
        GetSession(sessionId)?.GetSnapshot(snapshotId);

    public UiObservationEventPage ReadEvents(string sessionId, long afterSequence, int limit)
    {
        var session = GetSession(sessionId)
            ?? throw new KeyNotFoundException("Observation session was not found or has expired.");
        return session.ReadEvents(afterSequence, limit);
    }

    public async Task<UiObservationEventPage> WaitForEventsAsync(
        string sessionId,
        long afterSequence,
        int limit,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession(sessionId)
            ?? throw new KeyNotFoundException("Observation session was not found or has expired.");
        return await session.WaitForEventsAsync(
            afterSequence,
            limit,
            timeout,
            cancellationToken).ConfigureAwait(false);
    }

    public bool RequestRefresh(string sessionId) =>
        GetSession(sessionId)?.RequestRefresh() ?? false;

    public async Task<UiObservationSessionStatus?> StopAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession(sessionId);
        if (session is null)
        {
            return null;
        }

        await session.StopAsync(cancellationToken).ConfigureAwait(false);
        // An explicit manager stop is the API boundary for releasing the
        // exact-window reservation. Logical session completion remains
        // independent from potentially blocked provider cleanup, but a
        // successful StopAsync call must not return while that cleanup is
        // still joinable in the background. WaitAsync only cancels this
        // caller's wait; the session-owned mandatory cleanup continues with
        // CancellationToken.None.
        await session.SignalSourceCleanup
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        return session.Status;
    }

    private UiObservationSession? GetSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        List<UiObservationSession>? pruned;
        UiObservationSession? session;
        lock (_gate)
        {
            pruned = PruneTerminalSessionsUnsafe(DateTimeOffset.UtcNow);
            session = _sessions.GetValueOrDefault(sessionId);
        }

        DisposeSessionsQuietly(pruned);
        return session;
    }

    private bool IsWindowAlive(long nativeWindowHandle)
    {
        try
        {
            return _windowProbe.IsWindowAlive(nativeWindowHandle);
        }
        catch
        {
            return false;
        }
    }

    private List<UiObservationSession> PruneTerminalSessionsUnsafe(DateTimeOffset now)
    {
        var terminal = _sessions.Values
            .Where(session => session.Status.IsTerminal
                && session.Completion.IsCompleted
                && session.SignalSourceCleanup.IsCompleted
                && session.SignalSourceCleanupSucceeded)
            .OrderByDescending(session => session.Status.EndedAtUtc)
            .ToArray();
        var expiredBefore = now - _options.SafeTerminalRetention;
        var remove = terminal
            .Where((session, index) =>
                index >= _options.SafeMaximumTerminalSessions
                || session.Status.EndedAtUtc < expiredBefore)
            .ToList();

        foreach (var session in remove)
        {
            _sessions.Remove(session.Id);
        }

        return remove;
    }

    private static bool IsHandleReserved(UiObservationSession session) =>
        !session.Status.IsTerminal
        || !session.SignalSourceCleanup.IsCompleted
        || !session.SignalSourceCleanupSucceeded;

    private static void DisposeSessionsQuietly(IEnumerable<UiObservationSession>? sessions)
    {
        if (sessions is null)
        {
            return;
        }

        foreach (var session in sessions)
        {
            _ = DisposeSessionQuietlyAsync(session);
        }
    }

    private static async Task DisposeSessionQuietlyAsync(UiObservationSession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Terminal cleanup is observed here and must not become an unobserved task fault.
        }
    }

    private static async Task DisposeSignalSourceQuietlyAsync(IUiObservationSignalSource signalSource)
    {
        try
        {
            await signalSource.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Factory cleanup cannot expose provider failures to callers.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        UiObservationSession[] sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToArray();
            _sessions.Clear();
        }

        foreach (var session in sessions)
        {
            await DisposeSessionQuietlyAsync(session).ConfigureAwait(false);
        }
    }
}
