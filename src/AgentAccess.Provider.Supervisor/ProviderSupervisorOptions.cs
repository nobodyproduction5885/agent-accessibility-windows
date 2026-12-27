using AgentAccess.Provider.Protocol;

namespace AgentAccess.Provider.Supervisor;

public sealed record ProviderSupervisorOptions(
    string WorkerExecutablePath,
    TimeSpan StartupTimeout,
    TimeSpan RequestTimeout,
    TimeSpan HeartbeatInterval,
    TimeSpan HeartbeatTimeout,
    int MaximumFrameBytes,
    int MaximumRestarts,
    TimeSpan RestartWindow,
    TimeSpan MinimumRestartBackoff,
    TimeSpan MaximumRestartBackoff)
{
    public int CaptureMaxDepth { get; init; } =
        ProviderProtocolConstants.DefaultCaptureMaxDepth;

    public int CaptureMaxElements { get; init; } =
        ProviderProtocolConstants.DefaultCaptureMaxElements;

    public int CaptureMaxValueLength { get; init; } =
        ProviderProtocolConstants.DefaultCaptureMaxValueLength;

    public static ProviderSupervisorOptions FromApplicationBaseDirectory() =>
        new(
            ProviderWorkerLocator.ResolveDefault(),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(8),
            ProviderProtocolConstants.DefaultMaxFrameBytes,
            MaximumRestarts: 3,
            RestartWindow: TimeSpan.FromMinutes(5),
            MinimumRestartBackoff: TimeSpan.FromMilliseconds(250),
            MaximumRestartBackoff: TimeSpan.FromSeconds(5));

    public ProviderSupervisorOptions Validate()
    {
        var fullPath = ProviderWorkerLocator.Validate(
            WorkerExecutablePath,
            requireApplicationDirectory: false);
        if (StartupTimeout < TimeSpan.FromMilliseconds(250)
            || StartupTimeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentOutOfRangeException(nameof(StartupTimeout));
        }

        if (RequestTimeout < TimeSpan.FromMilliseconds(100)
            || RequestTimeout > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentOutOfRangeException(nameof(RequestTimeout));
        }

        if (HeartbeatInterval < TimeSpan.FromMilliseconds(250)
            || HeartbeatInterval > TimeSpan.FromMinutes(1)
            || HeartbeatTimeout <= HeartbeatInterval
            || HeartbeatTimeout > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentOutOfRangeException(nameof(HeartbeatTimeout));
        }

        if (MaximumFrameBytes is < 1024
            or > ProviderProtocolConstants.MaximumFrameBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(MaximumFrameBytes));
        }

        if (MaximumRestarts is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(MaximumRestarts));
        }

        if (CaptureMaxDepth is < ProviderProtocolConstants.MinimumCaptureMaxDepth
            or > ProviderProtocolConstants.MaximumCaptureMaxDepth)
        {
            throw new ArgumentOutOfRangeException(nameof(CaptureMaxDepth));
        }

        if (CaptureMaxElements is < ProviderProtocolConstants.MinimumCaptureMaxElements
            or > ProviderProtocolConstants.MaximumCaptureMaxElements)
        {
            throw new ArgumentOutOfRangeException(nameof(CaptureMaxElements));
        }

        if (CaptureMaxValueLength is < ProviderProtocolConstants.MinimumCaptureMaxValueLength
            or > ProviderProtocolConstants.MaximumCaptureMaxValueLength)
        {
            throw new ArgumentOutOfRangeException(nameof(CaptureMaxValueLength));
        }

        if (RestartWindow < TimeSpan.FromSeconds(1)
            || RestartWindow > TimeSpan.FromDays(1)
            || MinimumRestartBackoff < TimeSpan.Zero
            || MaximumRestartBackoff < MinimumRestartBackoff
            || MaximumRestartBackoff > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentOutOfRangeException(nameof(RestartWindow));
        }

        return this with { WorkerExecutablePath = fullPath };
    }
}
