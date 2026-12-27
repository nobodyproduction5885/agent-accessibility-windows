using AgentAccess.Core;
using AgentAccess.Provider.Supervisor;

namespace AgentAccess.Api;

public sealed class ProviderRuntimeFacade :
    IUiSnapshotSource,
    IUiWindowSource,
    IUiActionBroker,
    IUiObservationSnapshotSource,
    IUiObservationSignalSourceFactory,
    IUiObservationWindowProbe,
    IProviderHealthSource,
    IProviderSnapshotMetadataSource,
    IUiActionRegistryState
{
    private readonly ProviderSupervisor _provider;

    public ProviderRuntimeFacade(ProviderSupervisor provider)
    {
        _provider = provider
            ?? throw new ArgumentNullException(nameof(provider));
    }

    public ProviderHealthSnapshot Health => _provider.Health;

    public string? CurrentSnapshotId => _provider.CurrentSnapshotId;

    public int Count => _provider.Count;

    public void Invalidate() => _provider.Invalidate();

    public Task<IReadOnlyList<UiWindowCandidate>> ListWindowsAsync(
        CancellationToken cancellationToken = default) =>
        _provider.ListWindowsAsync(cancellationToken);

    public Task<UiSnapshot> CaptureActiveWindowAsync(
        CancellationToken cancellationToken = default) =>
        _provider.CaptureActiveWindowAsync(cancellationToken);

    public Task<UiSnapshot> CaptureWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default) =>
        _provider.CaptureWindowAsync(
            nativeWindowHandle,
            cancellationToken);

    public Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default) =>
        _provider.CaptureObservationWindowAsync(
            nativeWindowHandle,
            cancellationToken);

    public Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        UiCaptureBounds bounds,
        CancellationToken cancellationToken = default) =>
        _provider.CaptureObservationWindowAsync(
            nativeWindowHandle,
            bounds,
            cancellationToken);

    public Task<UiActionResult> ExecuteAsync(
        UiActionRequest request,
        CancellationToken cancellationToken = default) =>
        _provider.ExecuteAsync(request, cancellationToken);

    public IUiObservationSignalSource Create() =>
        _provider.Create();

    public bool IsWindowAlive(long nativeWindowHandle)
    {
        var state = _provider.Health.State;
        return nativeWindowHandle > 0
            && state is not ProviderSupervisorState.Faulted
                and not ProviderSupervisorState.Stopping;
    }

    public bool TryGetSnapshotMetadata(
        string snapshotId,
        out ProviderSnapshotMetadata? metadata) =>
        _provider.TryGetSnapshotMetadata(snapshotId, out metadata);

}
