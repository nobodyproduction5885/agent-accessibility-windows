namespace AgentAccess.Core;

public interface IUiSnapshotSource
{
    Task<UiSnapshot> CaptureActiveWindowAsync(CancellationToken cancellationToken = default);
}

public interface IUiWindowSource : IUiSnapshotSource
{
    Task<IReadOnlyList<UiWindowCandidate>> ListWindowsAsync(CancellationToken cancellationToken = default);
    Task<UiSnapshot> CaptureWindowAsync(long nativeWindowHandle, CancellationToken cancellationToken = default);
}

public interface IUiStateStore
{
    UiSnapshot? Latest { get; }
    UiSnapshotDiff? LatestDiff { get; }
    IReadOnlyCollection<UiSnapshot> Recent { get; }
    UiSnapshotDiff Add(UiSnapshot snapshot);
    UiSnapshot? Get(string snapshotId);
}

public interface IUiSnapshotDiffer
{
    UiSnapshotDiff Diff(UiSnapshot? previous, UiSnapshot current);
}

public interface IUiActionBroker
{
    Task<UiActionResult> ExecuteAsync(UiActionRequest request, CancellationToken cancellationToken = default);
}

public interface IUiActionPolicy
{
    UiPolicyDecision Evaluate(UiActionContext context);
}
