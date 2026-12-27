namespace AgentAccess.Observation;

public sealed record UiObservationOptions(
    TimeSpan DebounceDelay,
    TimeSpan CaptureTimeout,
    int JournalCapacity,
    int SnapshotCapacity,
    int SignalCapacity,
    int MaxConsecutiveFailures,
    AgentAccess.Core.UiCaptureBounds CaptureBounds)
{
    public static UiObservationOptions Validate(AgentAccess.Core.UiObservationStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!AgentAccess.Core.AgentAccessObservationVersion
            .IsSupportedStartSchema(request.SchemaVersion))
        {
            throw new UiObservationValidationException(
                "UNSUPPORTED_OBSERVATION_SCHEMA",
                "The observation request schema version is not supported.");
        }

        if (request.NativeWindowHandle <= 0)
        {
            throw new UiObservationValidationException(
                "INVALID_NATIVE_WINDOW_HANDLE",
                "A positive native window handle is required.");
        }

        ValidateRange(nameof(request.DebounceMs), request.DebounceMs, 25, 5000);
        ValidateRange(nameof(request.CaptureTimeoutMs), request.CaptureTimeoutMs, 100, 60000);
        ValidateRange(nameof(request.JournalCapacity), request.JournalCapacity, 32, 10000);
        ValidateRange(nameof(request.SnapshotCapacity), request.SnapshotCapacity, 2, 500);
        ValidateRange(nameof(request.SignalCapacity), request.SignalCapacity, 8, 10000);
        ValidateRange(nameof(request.MaxConsecutiveFailures), request.MaxConsecutiveFailures, 1, 100);
        ValidateRange(nameof(request.MaxDepth), request.MaxDepth, 1, 40);
        ValidateRange(nameof(request.MaxElements), request.MaxElements, 10, 10000);
        ValidateRange(nameof(request.MaxValueLength), request.MaxValueLength, 0, 20000);

        return new UiObservationOptions(
            TimeSpan.FromMilliseconds(request.DebounceMs),
            TimeSpan.FromMilliseconds(request.CaptureTimeoutMs),
            request.JournalCapacity,
            request.SnapshotCapacity,
            request.SignalCapacity,
            request.MaxConsecutiveFailures,
            new AgentAccess.Core.UiCaptureBounds(
                request.MaxDepth,
                request.MaxElements,
                request.MaxValueLength));
    }

    public static UiObservationOptions FromRequest(AgentAccess.Core.UiObservationStartRequest request) =>
        Validate(request);

    private static void ValidateRange(string name, int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum)
        {
            throw new UiObservationValidationException(
                "INVALID_OBSERVATION_OPTION",
                $"{name} must be an integer from {minimum} through {maximum}.");
        }
    }
}

public sealed record UiObservationManagerOptions(
    int MaximumSessions = 16,
    int MaximumTerminalSessions = 32,
    TimeSpan? TerminalRetention = null)
{
    public int SafeMaximumSessions => Math.Clamp(MaximumSessions, 1, 128);
    public int SafeMaximumTerminalSessions => Math.Clamp(MaximumTerminalSessions, 1, 500);
    public TimeSpan SafeTerminalRetention =>
        TimeSpan.FromMinutes(Math.Clamp((TerminalRetention ?? TimeSpan.FromMinutes(30)).TotalMinutes, 1, 1440));
}
