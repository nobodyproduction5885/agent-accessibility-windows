using AutomationElement = AgentAccess.Windows.NativeCaptureElement;
using AgentAccess.Core;

namespace AgentAccess.Windows;

public sealed class UiaElementRegistry : IUiActionRegistryPublisher
{
    private RegistryState _state = RegistryState.Empty;

    public string? CurrentSnapshotId => Volatile.Read(ref _state).SnapshotId;
    public long CurrentWindowHandle => Volatile.Read(ref _state).NativeWindowHandle;
    public int Count => Volatile.Read(ref _state).ElementCount;

    internal void Replace(
        UiSnapshot snapshot,
        long processStartTimeUtcTicks,
        IReadOnlyDictionary<string, AutomationElement> elements)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(elements);
        var root = snapshot.Elements.First(element => element.ParentId is null);

        var copy = new Dictionary<string, UiaRegisteredElement>(
            elements.Count,
            StringComparer.Ordinal);
        foreach (var pair in elements)
        {
            var captured = snapshot.Find(pair.Key)
                ?? throw new InvalidOperationException("The captured element is unavailable.");
            copy[pair.Key] = new UiaRegisteredElement(
                pair.Value.Native,
                snapshot.Window.NativeWindowHandle,
                captured.ProcessId,
                captured.RuntimeId.ToArray(),
                root.RuntimeId.ToArray(),
                captured.ProcessId == snapshot.Window.ProcessId
                    ? processStartTimeUtcTicks : 0);
        }

        var next = new RegistryState(
            snapshot.Id,
            snapshot.Window.NativeWindowHandle,
            copy.Count,
            new System.Collections.ObjectModel.ReadOnlyDictionary<
                string,
                UiaRegisteredElement>(copy));
        Interlocked.Exchange(ref _state, next);
    }

    public void PublishExternal(string snapshotId, int elementCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotId);
        if (elementCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(elementCount));
        }

        Interlocked.Exchange(
            ref _state,
            new RegistryState(
                snapshotId,
                0,
                elementCount,
                new System.Collections.ObjectModel.ReadOnlyDictionary<
                    string,
                    UiaRegisteredElement>(
                    new Dictionary<string, UiaRegisteredElement>(
                        StringComparer.Ordinal))));
    }

    public void Invalidate() =>
        Interlocked.Exchange(ref _state, RegistryState.Empty);

    internal UiaElementLookupStatus TryGet(
        string snapshotId,
        string elementId,
        out UiaRegisteredElement? element)
    {
        var state = Volatile.Read(ref _state);
        element = null;

        if (!string.Equals(snapshotId, state.SnapshotId, StringComparison.Ordinal))
        {
            return UiaElementLookupStatus.SnapshotMismatch;
        }

        if (!state.Elements.TryGetValue(elementId, out var found))
        {
            return UiaElementLookupStatus.ElementNotFound;
        }

        element = found;
        return UiaElementLookupStatus.Found;
    }

    private sealed record RegistryState(
        string? SnapshotId,
        long NativeWindowHandle,
        int ElementCount,
        IReadOnlyDictionary<string, UiaRegisteredElement> Elements)
    {
        public static RegistryState Empty { get; } = new(
            null,
            0,
            0,
            new System.Collections.ObjectModel.ReadOnlyDictionary<
                string,
                UiaRegisteredElement>(
                new Dictionary<string, UiaRegisteredElement>(
                    StringComparer.Ordinal)));
    }
}

internal sealed record UiaRegisteredElement(
    Interop.UIAutomationClient.IUIAutomationElement Element,
    long NativeWindowHandle,
    int ProcessId,
    IReadOnlyList<int> RuntimeId,
    IReadOnlyList<int> RootRuntimeId,
    long ProcessStartTimeUtcTicks)
{
    internal UiNativeActionBinding ToActionBinding() => new(
        NativeWindowHandle, ProcessId, ProcessStartTimeUtcTicks, RootRuntimeId, RuntimeId);

    public bool HasStableMutationIdentity =>
        NativeWindowHandle > 0
        && ProcessId > 0
        && RuntimeId.Count > 0
        && RootRuntimeId.Count > 0
        && ProcessStartTimeUtcTicks > 0;
}

internal enum UiaElementLookupStatus
{
    Found,
    SnapshotMismatch,
    ElementNotFound
}
