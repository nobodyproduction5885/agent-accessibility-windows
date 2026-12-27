using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using AutomationElement = AgentAccess.Windows.NativeCaptureElement;
using AgentAccess.Core;
using AgentAccess.Observation;
using AgentAccess.State;

namespace AgentAccess.Windows;

public sealed partial class UiaSnapshotSource : IUiWindowSource, IUiObservationSnapshotSource
{
    private readonly UiaElementRegistry _registry;
    private readonly UiaOperationExecutor _executor;
    private readonly UiaSnapshotOptions _options;

    public UiaSnapshotSource(
        UiaElementRegistry registry,
        UiaOperationExecutor executor,
        UiaSnapshotOptions? options = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _options = (options ?? new UiaSnapshotOptions()).Clamp();
    }

    public Task<UiSnapshot> CaptureActiveWindowAsync(CancellationToken cancellationToken = default) =>
        _executor.ExecuteAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var windowHandle = NativeMethods.GetBestTargetWindow();
            if (windowHandle == nint.Zero)
            {
                throw new InvalidOperationException(
                    "No visible non-self foreground window could be located.");
            }

            return Capture(windowHandle, cancellationToken, publishRegistry: true, _options);
        }, cancellationToken);

    public Task<IReadOnlyList<UiWindowCandidate>> ListWindowsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(NativeMethods.ListTopLevelWindows());
    }

    public Task<UiSnapshot> CaptureWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default)
    {
        ValidateWindowHandle(nativeWindowHandle);
        return _executor.ExecuteAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!NativeMethods.IsValidWindowHandle(nativeWindowHandle))
            {
                throw new InvalidOperationException(
                    $"Window handle {nativeWindowHandle} is no longer valid.");
            }

            return Capture(
                (nint)nativeWindowHandle,
                cancellationToken,
                publishRegistry: true,
                _options);
        }, cancellationToken);
    }

    public Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default)
        => CaptureObservationWindowAsync(
            nativeWindowHandle,
            new UiCaptureBounds(
                _options.MaxDepth,
                _options.MaxElements,
                _options.MaxValueLength),
            cancellationToken);

    public Task<UiSnapshot> CaptureObservationWindowAsync(
        long nativeWindowHandle,
        UiCaptureBounds bounds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        ValidateWindowHandle(nativeWindowHandle);
        var options = new UiaSnapshotOptions(
            bounds.MaxDepth,
            bounds.MaxElements,
            bounds.MaxValueLength);
        if (options != options.Clamp())
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        return _executor.ExecuteAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!NativeMethods.IsValidWindowHandle(nativeWindowHandle))
            {
                throw new UiObservationWindowUnavailableException(
                    $"Window handle {nativeWindowHandle} is no longer valid.");
            }

            return Capture(
                (nint)nativeWindowHandle,
                cancellationToken,
                publishRegistry: false,
                options);
        }, cancellationToken);
    }

    private UiSnapshot Capture(
        nint windowHandle,
        CancellationToken cancellationToken,
        bool publishRegistry,
        UiaSnapshotOptions options)
    {
        var root = AutomationElement.FromHandle(windowHandle, publishRegistry)
            ?? throw new UiObservationWindowUnavailableException(
                "Windows UI Automation did not return an element for the target window.");

        var timestamp = DateTimeOffset.UtcNow;
        var elements = new List<UiElement>(options.MaxElements);
        var registry = new Dictionary<string, AutomationElement>(StringComparer.Ordinal);
        var truncated = false;
        var rootHandle = windowHandle.ToInt64();

        var rootInfo = ReadInfo(root, rootHandle);
        var processStartTime = BackgroundSafeUiaActionClient.ReadProcessStartTime(
            rootInfo.ProcessId);
        var rootFingerprint = BuildFingerprint(
            rootInfo,
            $"window:{rootHandle}:{rootInfo.ProcessId}",
            depth: 0,
            siblingIndex: 0);

        _ = Walk(
            root,
            parentId: null,
            parentFingerprint: rootFingerprint,
            depth: 0,
            siblingIndex: 0,
            rootHandle,
            elements,
            registry,
            options,
            cancellationToken,
            ref truncated);

        var rootElement = elements.FirstOrDefault()
            ?? throw new InvalidOperationException(
                "The target window produced an empty UI Automation tree.");

        var authoritativeFocusRead = TryGetFocusedRuntimeId(root,
            out var authoritativeFocusedRuntimeId);
        var focused = CanonicalizeFocusForSnapshot(
            elements,
            authoritativeFocusRead,
            authoritativeFocusedRuntimeId);

        var processId = rootElement.ProcessId;
        var snapshotId = FingerprintIdFactory.CreateSnapshotId(timestamp, processId, rootHandle);
        var title = string.IsNullOrWhiteSpace(rootElement.Name)
            ? NativeMethods.TryGetWindowTitle(rootHandle) ?? "Untitled window"
            : rootElement.Name;
        var window = new UiWindow(
            rootElement.Id,
            title,
            processId,
            NativeMethods.TryGetProcessName(processId),
            rootHandle);
        var snapshot = new UiSnapshot(
            snapshotId,
            timestamp,
            window,
            focused,
            elements.ToArray(),
            truncated,
            options.MaxDepth,
            options.MaxElements);

        if (publishRegistry)
        {
            // User-requested captures publish one complete action registry atomically.
            _registry.Replace(snapshot, processStartTime, registry);
        }

        // Background observation is deliberately read-only and never replaces
        // the action registry. Otherwise every live event could invalidate a
        // separately reviewed and authorized semantic action.
        return snapshot;
    }

    internal static string? CanonicalizeFocusForSnapshot(
        List<UiElement> elements,
        bool authoritativeFocusRead,
        IReadOnlyList<int> authoritativeFocusedRuntimeId)
    {
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentNullException.ThrowIfNull(authoritativeFocusedRuntimeId);

        string? focusedElementId;
        if (authoritativeFocusRead)
        {
            focusedElementId = authoritativeFocusedRuntimeId.Count == 0
                ? null
                : elements.FirstOrDefault(element =>
                    element.RuntimeId.SequenceEqual(
                        authoritativeFocusedRuntimeId))?.Id;
        }
        else
        {
            // If the final authoritative read itself is unavailable, preserve
            // one deterministic focus candidate from the bounded tree walk.
            focusedElementId = elements.FirstOrDefault(
                element => element.State.Focused)?.Id;
        }

        for (var index = 0; index < elements.Count; index++)
        {
            var element = elements[index];
            var isFocused = string.Equals(
                element.Id,
                focusedElementId,
                StringComparison.Ordinal);
            if (element.State.Focused != isFocused)
            {
                elements[index] = element with
                {
                    State = element.State with { Focused = isFocused }
                };
            }
        }

        return focusedElementId;
    }

    private string? Walk(
        AutomationElement element,
        string? parentId,
        string parentFingerprint,
        int depth,
        int siblingIndex,
        long rootWindowHandle,
        List<UiElement> output,
        Dictionary<string, AutomationElement> registry,
        UiaSnapshotOptions options,
        CancellationToken cancellationToken,
        ref bool truncated)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (output.Count >= options.MaxElements)
        {
            truncated = true;
            return null;
        }

        ElementInfo info;
        try
        {
            info = ReadInfo(element, rootWindowHandle);
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
        catch (COMException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var fingerprint = depth == 0
            ? parentFingerprint
            : BuildFingerprint(info, parentFingerprint, depth, siblingIndex);
        fingerprint = MakeFingerprintUnique(fingerprint, registry, output.Count);
        var id = FingerprintIdFactory.CreateElementId(fingerprint);
        registry[id] = element;

        var childIds = new List<string>();
        var placeholderIndex = output.Count;
        output.Add(BuildElement(
            id,
            parentId,
            info,
            childIds,
            depth,
            fingerprint,
            options));

        var firstChild = SafeGetFirstChild(element);
        if (depth >= options.MaxDepth)
        {
            if (firstChild is not null)
            {
                truncated = true;
            }
        }
        else
        {
            var child = firstChild;
            var childIndex = 0;
            while (child is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (output.Count >= options.MaxElements)
                {
                    truncated = true;
                    break;
                }

                var currentChild = child;
                child = SafeGetNextSibling(currentChild);
                var childId = Walk(
                    currentChild,
                    id,
                    fingerprint,
                    depth + 1,
                    childIndex++,
                    rootWindowHandle,
                    output,
                    registry,
                    options,
                    cancellationToken,
                    ref truncated);
                if (childId is not null)
                {
                    childIds.Add(childId);
                }
            }
        }

        output[placeholderIndex] = output[placeholderIndex] with
        {
            Children = childIds.ToArray()
        };
        return id;
    }

    private UiElement BuildElement(
        string id,
        string? parentId,
        ElementInfo info,
        IReadOnlyList<string> children,
        int depth,
        string fingerprint,
        UiaSnapshotOptions options)
    {
        var actions = GetSupportedActions(info);
        return new UiElement(
            id,
            parentId,
            UiaRoleMapper.Map(info.ControlType),
            info.Name,
            info.IsPassword ? null : Truncate(info.Value, options.MaxValueLength),
            info.AutomationId,
            info.ClassName,
            info.FrameworkId,
            info.LocalizedControlType,
            NormalizeBounds(info.Bounds),
            new UiElementState(
                info.IsEnabled,
                info.IsOffscreen,
                info.HasKeyboardFocus,
                info.IsKeyboardFocusable,
                info.IsPassword,
                info.IsReadOnly,
                info.IsSelected,
                info.ToggleState,
                info.ExpandCollapseState,
                info.RangeValue,
                info.RangeMinimum,
                info.RangeMaximum,
                info.HorizontalScrollPercent,
                info.VerticalScrollPercent),
            info.PatternNames,
            actions,
            children,
            depth,
            info.ProcessId,
            info.NativeWindowHandle,
            info.RuntimeId,
            fingerprint);
    }

    private static ElementInfo ReadInfo(AutomationElement element, long rootWindowHandle)
    {
        var current = element.Current;
        var patterns = SafeGetSupportedPatterns(element);
        var hasValue = patterns.Contains(ValuePattern.Pattern);
        var hasRange = patterns.Contains(RangeValuePattern.Pattern);
        var hasSelection = patterns.Contains(SelectionItemPattern.Pattern);
        var hasToggle = patterns.Contains(TogglePattern.Pattern);
        var hasExpansion = patterns.Contains(ExpandCollapsePattern.Pattern);
        var hasScroll = patterns.Contains(ScrollPattern.Pattern);
        string? value = null;
        var readOnly = false;
        bool? selected = null;
        UiToggleState? toggle = null;
        UiExpandCollapseState? expansion = null;
        double? rangeValue = null, minimum = null, maximum = null;
        double? horizontal = null, vertical = null;
        var canHorizontal = false;
        var canVertical = false;
        T Read<T>(AutomationProperty property) =>
            element.GetCurrentPropertyValue(property, ignoreDefaultValue: true) is T result
                ? result : throw new InvalidOperationException("Optional provider state unavailable.");
        if (hasValue)
        {
            SafeReadProviderState(() =>
            {
                readOnly = Read<bool>(ValuePattern.IsReadOnlyProperty);
                if (!current.IsPassword)
                {
                    value = Read<string>(ValuePattern.ValueProperty);
                    if (current.IsPassword) value = null;
                }
            });
        }
        if (hasRange)
        {
            SafeReadProviderState(() =>
            {
                rangeValue = FiniteOrNull(Read<double>(RangeValuePattern.ValueProperty));
                minimum = FiniteOrNull(Read<double>(RangeValuePattern.MinimumProperty));
                maximum = FiniteOrNull(Read<double>(RangeValuePattern.MaximumProperty));
                readOnly |= Read<bool>(RangeValuePattern.IsReadOnlyProperty);
            });
        }
        if (hasSelection)
            SafeReadProviderState(() => selected = Read<bool>(SelectionItemPattern.IsSelectedProperty));
        if (hasToggle)
            SafeReadProviderState(() => toggle = MapToggleState(Read<ToggleState>(TogglePattern.ToggleStateProperty)));
        if (hasExpansion)
            SafeReadProviderState(() => expansion = MapExpandCollapseState(
                Read<ExpandCollapseState>(ExpandCollapsePattern.ExpandCollapseStateProperty)));
        if (hasScroll)
        {
            SafeReadProviderState(() =>
            {
                canHorizontal = Read<bool>(ScrollPattern.HorizontallyScrollableProperty);
                canVertical = Read<bool>(ScrollPattern.VerticallyScrollableProperty);
                horizontal = canHorizontal ? FiniteOrNull(Read<double>(ScrollPattern.HorizontalScrollPercentProperty)) : null;
                vertical = canVertical ? FiniteOrNull(Read<double>(ScrollPattern.VerticalScrollPercentProperty)) : null;
            });
        }
        return new ElementInfo(
            current.Name ?? string.Empty, current.AutomationId ?? string.Empty,
            current.ClassName ?? string.Empty, current.FrameworkId ?? string.Empty,
            current.LocalizedControlType ?? string.Empty, current.ControlType,
            current.BoundingRectangle, current.IsEnabled, current.IsOffscreen,
            current.HasKeyboardFocus, current.IsKeyboardFocusable, current.IsPassword,
            readOnly, current.ProcessId,
            current.NativeWindowHandle == 0 ? rootWindowHandle : current.NativeWindowHandle,
            SafeGetRuntimeId(element), value, selected, toggle, expansion,
            rangeValue, minimum, maximum, horizontal, vertical, canHorizontal, canVertical,
            patterns.Contains(InvokePattern.Pattern), hasValue, hasRange, hasToggle,
            hasSelection, hasExpansion, hasScroll,
            patterns.Select(pattern => pattern.ProgrammaticName).Order(StringComparer.Ordinal).ToArray());
    }

    private static void ValidateWindowHandle(long nativeWindowHandle)
    {
        if (nativeWindowHandle == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nativeWindowHandle),
                "A non-zero native window handle is required.");
        }
    }
}
