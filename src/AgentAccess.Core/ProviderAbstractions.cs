namespace AgentAccess.Core;

public enum ProviderSupervisorState
{
    Stopped,
    Starting,
    Ready,
    Degraded,
    Restarting,
    Faulted,
    Stopping
}

public sealed record ProviderHealthSnapshot(
    ProviderSupervisorState State,
    long Generation,
    int? WorkerProcessId,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? LastHeartbeatUtc,
    DateTimeOffset LastTransitionAtUtc,
    int ActiveRequests,
    int ActiveObservations,
    int RestartCount,
    int RestartBudgetRemaining,
    string? LastFailureCode,
    string ProtocolVersion,
    bool PackageIdentityVerified,
    string SchemaVersion = "1.0");

public sealed record ProviderSnapshotMetadata(
    string SnapshotId,
    long Generation,
    string? RegistryToken,
    bool ActionCapable,
    int ElementCount,
    bool Truncated,
    double CaptureDurationMs,
    string? FailureCode,
    DateTimeOffset CapturedAtUtc,
    string SchemaVersion = "1.0");

public interface IProviderHealthSource
{
    ProviderHealthSnapshot Health { get; }
}

public interface IProviderSnapshotMetadataSource
{
    bool TryGetSnapshotMetadata(
        string snapshotId,
        out ProviderSnapshotMetadata? metadata);
}

public interface IUiActionRegistryState
{
    string? CurrentSnapshotId { get; }
    int Count { get; }
    void Invalidate();
}

public interface IUiActionRegistryPublisher : IUiActionRegistryState
{
    void PublishExternal(string snapshotId, int elementCount);
}
