using AgentAccess.Core;

namespace AgentAccess.Api;

public enum ProviderSnapshotAdmissionStatus
{
    Committed,
    TargetMismatch,
    Rejected
}

public readonly record struct ProviderSnapshotAdmissionResult(
    ProviderSnapshotAdmissionStatus Status,
    UiSnapshotDiff? Diff);

public static class ProviderSnapshotAdmission
{
    public static ProviderSnapshotAdmissionResult TryCommitExpectedWindow(
        UiSnapshot snapshot,
        long expectedNativeWindowHandle,
        int expectedProcessId,
        IUiStateStore store,
        IUiActionRegistryState registryState,
        Func<UiSnapshot, bool>? canCommit = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(registryState);

        if (snapshot.Window.NativeWindowHandle != expectedNativeWindowHandle
            || snapshot.Window.ProcessId != expectedProcessId)
        {
            registryState.Invalidate();
            return new ProviderSnapshotAdmissionResult(
                ProviderSnapshotAdmissionStatus.TargetMismatch,
                null);
        }

        bool accepted;
        try
        {
            accepted = canCommit?.Invoke(snapshot) ?? true;
        }
        catch
        {
            registryState.Invalidate();
            throw;
        }

        if (!accepted)
        {
            registryState.Invalidate();
            return new ProviderSnapshotAdmissionResult(
                ProviderSnapshotAdmissionStatus.Rejected,
                null);
        }

        try
        {
            return new ProviderSnapshotAdmissionResult(
                ProviderSnapshotAdmissionStatus.Committed,
                store.Add(snapshot));
        }
        catch
        {
            registryState.Invalidate();
            throw;
        }
    }
}
