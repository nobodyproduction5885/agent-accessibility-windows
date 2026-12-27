using System.Text.Json.Serialization;

namespace AgentAccess.Core;

// Capture-time identity only. No provider object or lookup alias crosses IPC.
public sealed class UiNativeActionBinding
{
    [JsonConstructor]
    public UiNativeActionBinding(
        long nativeWindowHandle,
        int processId,
        long processStartTimeUtcTicks,
        IReadOnlyList<int> rootRuntimeId,
        IReadOnlyList<int> runtimeId)
    {
        ArgumentNullException.ThrowIfNull(rootRuntimeId);
        ArgumentNullException.ThrowIfNull(runtimeId);
        NativeWindowHandle = nativeWindowHandle;
        ProcessId = processId;
        ProcessStartTimeUtcTicks = processStartTimeUtcTicks;
        RootRuntimeId = Array.AsReadOnly(rootRuntimeId.ToArray());
        RuntimeId = Array.AsReadOnly(runtimeId.ToArray());
    }

    public long NativeWindowHandle { get; }
    public int ProcessId { get; }
    public long ProcessStartTimeUtcTicks { get; }
    public IReadOnlyList<int> RootRuntimeId { get; }
    public IReadOnlyList<int> RuntimeId { get; }

    [JsonIgnore]
    public bool HasStableMutationIdentity =>
        NativeWindowHandle > 0
        && ProcessId > 0
        && ProcessStartTimeUtcTicks > 0
        && RootRuntimeId.Count is > 0 and <= 64
        && RuntimeId.Count is > 0 and <= 64;
}
