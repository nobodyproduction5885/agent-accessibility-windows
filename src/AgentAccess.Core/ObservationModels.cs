using System.Text.Json.Serialization;

namespace AgentAccess.Core;

public static class AgentAccessObservationVersion
{
    public const string Schema = "1.1";
    public const string LegacyStartSchema = "1.0";

    public static bool IsSupportedStartSchema(string? schemaVersion) =>
        string.Equals(schemaVersion, Schema, StringComparison.Ordinal)
        || string.Equals(
            schemaVersion,
            LegacyStartSchema,
            StringComparison.Ordinal);
}

public enum UiObservationSignalKind
{
    InitialCapture,
    FocusChanged,
    PropertyChanged,
    StructureChanged,
    WindowClosed,
    ProviderGenerationLost,
    ManualRefresh
}

public enum UiObservationEventKind
{
    SessionStarted,
    SignalBatchReceived,
    SignalsDropped,
    CaptureStarted,
    SnapshotCaptured,
    SnapshotUnchanged,
    CaptureTimedOut,
    CaptureFailed,
    WindowLost,
    ProviderGenerationLost,
    SessionStopping,
    SessionStopped,
    SessionFaulted
}

public enum UiObservationSessionState
{
    Starting,
    Running,
    Stopping,
    Stopped,
    WindowLost,
    Faulted
}

public sealed record UiObservationSignal(
    UiObservationSignalKind Kind,
    DateTimeOffset OccurredAtUtc,
    string? PropertyName = null,
    [property: JsonIgnore] long DroppedBefore = 0);

public sealed record UiObservationChangeSummary(
    int AddedElements,
    int RemovedElements,
    int ChangedElements,
    bool FocusChanged,
    bool WindowChanged)
{
    public static UiObservationChangeSummary FromDiff(UiSnapshotDiff diff) => new(
        diff.AddedElementIds.Count,
        diff.RemovedElementIds.Count,
        diff.ChangedElements.Count,
        !string.Equals(
            diff.PreviousFocusedElementId,
            diff.CurrentFocusedElementId,
            StringComparison.Ordinal),
        diff.WindowChanged);
}

public sealed record UiObservationMetrics(
    long SignalsReceived,
    long SignalsCoalesced,
    long SignalsDropped,
    long CapturesAttempted,
    long CapturesSucceeded,
    long CapturesFailed,
    long CapturesTimedOut,
    int ConsecutiveFailures,
    double? LastCaptureDurationMs,
    double? AverageCaptureDurationMs,
    double? MaximumCaptureDurationMs,
    int LastElementCount,
    bool LastSnapshotTruncated);

public sealed record UiObservationEvent(
    long Sequence,
    [property: JsonRequired] string SessionId,
    DateTimeOffset OccurredAtUtc,
    UiObservationEventKind Kind,
    UiObservationSessionState State,
    IReadOnlyList<UiObservationSignalKind> Signals,
    string? SnapshotId,
    UiObservationChangeSummary? Changes,
    UiObservationMetrics Metrics,
    string? ErrorCode = null,
    string? Message = null,
    string SchemaVersion = AgentAccessObservationVersion.Schema);

public sealed record UiObservationEventPage(
    string SessionId,
    long RequestedAfterSequence,
    long? EarliestAvailableSequence,
    long? LatestSequence,
    long NextAfterSequence,
    bool CursorGap,
    IReadOnlyList<UiObservationEvent> Events,
    string SchemaVersion = AgentAccessObservationVersion.Schema)
{
    public bool HasUnreadEventsAfter(long sequence) =>
        LatestSequence is long latest && sequence < latest;
}

public sealed record UiObservationStartRequest(
    [property: JsonRequired] long NativeWindowHandle,
    int DebounceMs = 150,
    int CaptureTimeoutMs = 5000,
    int JournalCapacity = 1000,
    int SnapshotCapacity = 20,
    int SignalCapacity = 256,
    int MaxConsecutiveFailures = 5,
    int MaxDepth = 12,
    int MaxElements = 1200,
    int MaxValueLength = 4000,
    [property: JsonRequired] string SchemaVersion = AgentAccessObservationVersion.Schema);

public sealed record UiCaptureBounds(
    int MaxDepth = 12,
    int MaxElements = 1200,
    int MaxValueLength = 4000);

public sealed record UiObservationSessionStatus(
    string SessionId,
    long NativeWindowHandle,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    UiObservationSessionState State,
    string? LatestSnapshotId,
    int RetainedSnapshots,
    long? OldestRetainedEventSequence,
    long? NewestRetainedEventSequence,
    UiObservationMetrics Metrics,
    string? TerminalErrorCode,
    string? TerminalMessage,
    string SchemaVersion = AgentAccessObservationVersion.Schema)
{
    public bool IsTerminal => State is UiObservationSessionState.Stopped
        or UiObservationSessionState.WindowLost
        or UiObservationSessionState.Faulted;
}
