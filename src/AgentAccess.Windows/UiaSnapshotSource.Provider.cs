using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using AutomationElement = AgentAccess.Windows.NativeCaptureElement;
using AgentAccess.Core;
using AgentAccess.State;

namespace AgentAccess.Windows;

public sealed partial class UiaSnapshotSource
{
    private static void SafeReadProviderState(Action read)
    {
        try
        {
            read();
        }
        catch (ElementNotAvailableException)
        {
            // Dynamic pattern state is optional when the provider disappears.
        }
        catch (InvalidOperationException)
        {
            // A provider may advertise a pattern and reject a current-state read.
        }
        catch (COMException)
        {
            // Treat provider-specific COM failures as missing optional state.
        }
    }

    private static readonly (AutomationProperty Availability, AutomationPattern Pattern)[] PatternAvailability =
        typeof(System.Windows.Automation.AutomationElement).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.Name.StartsWith("Is", StringComparison.Ordinal)
                && field.Name.EndsWith("PatternAvailableProperty", StringComparison.Ordinal))
            .Select(field =>
            {
                var name = field.Name[2..^"AvailableProperty".Length];
                var patternType = typeof(System.Windows.Automation.AutomationElement).Assembly.GetType(
                    "System.Windows.Automation." + name);
                var pattern = patternType?.GetField("Pattern",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null);
                return (Availability: field.GetValue(null) as AutomationProperty,
                    Pattern: pattern as AutomationPattern);
            })
            .Where(item => item.Availability is not null && item.Pattern is not null)
            .Select(item => (item.Availability!, item.Pattern!)).ToArray();

    private static AutomationPattern[] SafeGetSupportedPatterns(AutomationElement element)
    {
        // Legacy GetSupportedPatterns obtains live action-pattern handles.
        // Snapshot perception reads availability/state properties only.
        var supported = new List<AutomationPattern>();
        foreach (var (availability, pattern) in PatternAvailability)
        {
            SafeReadProviderState(() =>
            {
                if (element.GetCurrentPropertyValue(availability, ignoreDefaultValue: true) is true)
                    supported.Add(pattern);
            });
        }
        return supported.ToArray();
    }

    private static IReadOnlyList<int> SafeGetRuntimeId(AutomationElement element)
    {
        try
        {
            return element.GetRuntimeId() ?? Array.Empty<int>();
        }
        catch (ElementNotAvailableException)
        {
            return Array.Empty<int>();
        }
        catch (InvalidOperationException)
        {
            return Array.Empty<int>();
        }
        catch (COMException)
        {
            return Array.Empty<int>();
        }
    }

    private static bool TryGetFocusedRuntimeId(
        NativeCaptureElement root,
        out IReadOnlyList<int> runtimeId)
    {
        try
        {
            var value = root.FocusedRuntimeId();
            if (value is null || value.Length == 0)
            {
                runtimeId = Array.Empty<int>();
                return false;
            }

            runtimeId = value;
            return true;
        }
        catch (ElementNotAvailableException)
        {
            runtimeId = Array.Empty<int>();
            return false;
        }
        catch (InvalidOperationException)
        {
            runtimeId = Array.Empty<int>();
            return false;
        }
        catch (COMException)
        {
            runtimeId = Array.Empty<int>();
            return false;
        }
    }

    private static AutomationElement? SafeGetFirstChild(AutomationElement element)
    {
        try
        {
            return element.FirstChild();
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static AutomationElement? SafeGetNextSibling(AutomationElement element)
    {
        try
        {
            return element.NextSibling();
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static IReadOnlyList<UiActionKind> GetSupportedActions(ElementInfo info)
    {
        var actions = new List<UiActionKind>();

        if (info.IsEnabled && info.IsKeyboardFocusable)
        {
            actions.Add(UiActionKind.Focus);
        }

        if (info.HasInvokePattern)
        {
            actions.Add(UiActionKind.Invoke);
        }

        if (info.HasValuePattern && !info.IsReadOnly)
        {
            actions.Add(UiActionKind.SetValue);
        }

        if (info.HasRangeValuePattern && !info.IsReadOnly && HasUsableRange(info))
        {
            actions.Add(UiActionKind.SetRangeValue);
        }

        if (info.HasTogglePattern)
        {
            actions.Add(UiActionKind.Toggle);
        }

        if (info.HasSelectionItemPattern)
        {
            actions.Add(UiActionKind.Select);
        }

        if (info.HasExpandCollapsePattern
            && info.ExpandCollapseState != UiExpandCollapseState.LeafNode)
        {
            actions.Add(UiActionKind.Expand);
            actions.Add(UiActionKind.Collapse);
        }

        if ((info.HasScrollPattern
                && (info.HorizontallyScrollable || info.VerticallyScrollable))
            || (info.IsOffscreen
                && info.PatternNames.Contains(ScrollItemPattern.Pattern.ProgrammaticName, StringComparer.Ordinal)))
        {
            actions.Add(UiActionKind.ScrollForward);
            actions.Add(UiActionKind.ScrollBackward);
        }

        return actions;
    }

    private static bool HasUsableRange(ElementInfo info) =>
        info.RangeValue is { } value
        && info.RangeMinimum is { } minimum
        && info.RangeMaximum is { } maximum
        && double.IsFinite(value)
        && double.IsFinite(minimum)
        && double.IsFinite(maximum)
        && minimum <= maximum
        && value >= minimum
        && value <= maximum;

    private static double? FiniteOrNull(double value) =>
        double.IsFinite(value) ? value : null;

    private static UiBounds NormalizeBounds(Rect bounds) =>
        new(
            FiniteOrZero(bounds.X),
            FiniteOrZero(bounds.Y),
            FiniteNonNegativeOrZero(bounds.Width),
            FiniteNonNegativeOrZero(bounds.Height));

    private static double FiniteOrZero(double value) =>
        double.IsFinite(value) ? value : 0d;

    private static double FiniteNonNegativeOrZero(double value) =>
        double.IsFinite(value) && value > 0d ? value : 0d;

    private static string BuildFingerprint(
        ElementInfo info,
        string parentFingerprint,
        int depth,
        int siblingIndex)
    {
        var role = UiaRoleMapper.Map(info.ControlType);
        var builder = new StringBuilder(parentFingerprint);
        builder.Append('|').Append(depth).Append('|').Append(role);

        if (info.RuntimeId.Count > 0)
        {
            builder.Append("|runtime:").AppendJoin('.', info.RuntimeId);
            return builder.ToString();
        }

        var structuralName = FirstNonEmpty(
            info.AutomationId,
            info.ClassName,
            info.Name,
            info.LocalizedControlType,
            "unnamed");
        builder.Append("|fallback:")
            .Append(siblingIndex)
            .Append('|').Append(structuralName)
            .Append('|').Append(info.FrameworkId);
        return builder.ToString();
    }

    private static string MakeFingerprintUnique(
        string fingerprint,
        IReadOnlyDictionary<string, AutomationElement> registry,
        int ordinal)
    {
        var candidate = fingerprint;
        var id = FingerprintIdFactory.CreateElementId(candidate);
        var collision = 0;
        while (registry.ContainsKey(id))
        {
            candidate = $"{fingerprint}|collision:{ordinal}:{++collision}";
            id = FingerprintIdFactory.CreateElementId(candidate);
        }

        return candidate;
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    private static string? Truncate(string? value, int maxLength)
    {
        if (value is null || maxLength <= 0)
        {
            return null;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private static UiToggleState MapToggleState(ToggleState state) => state switch
    {
        ToggleState.On => UiToggleState.On,
        ToggleState.Indeterminate => UiToggleState.Indeterminate,
        _ => UiToggleState.Off
    };

    private static UiExpandCollapseState MapExpandCollapseState(ExpandCollapseState state) => state switch
    {
        ExpandCollapseState.Expanded => UiExpandCollapseState.Expanded,
        ExpandCollapseState.PartiallyExpanded => UiExpandCollapseState.PartiallyExpanded,
        ExpandCollapseState.LeafNode => UiExpandCollapseState.LeafNode,
        _ => UiExpandCollapseState.Collapsed
    };

    private sealed record ElementInfo(
        string Name,
        string AutomationId,
        string ClassName,
        string FrameworkId,
        string LocalizedControlType,
        ControlType? ControlType,
        Rect Bounds,
        bool IsEnabled,
        bool IsOffscreen,
        bool HasKeyboardFocus,
        bool IsKeyboardFocusable,
        bool IsPassword,
        bool IsReadOnly,
        int ProcessId,
        long NativeWindowHandle,
        IReadOnlyList<int> RuntimeId,
        string? Value,
        bool? IsSelected,
        UiToggleState? ToggleState,
        UiExpandCollapseState? ExpandCollapseState,
        double? RangeValue,
        double? RangeMinimum,
        double? RangeMaximum,
        double? HorizontalScrollPercent,
        double? VerticalScrollPercent,
        bool HorizontallyScrollable,
        bool VerticallyScrollable,
        bool HasInvokePattern,
        bool HasValuePattern,
        bool HasRangeValuePattern,
        bool HasTogglePattern,
        bool HasSelectionItemPattern,
        bool HasExpandCollapsePattern,
        bool HasScrollPattern,
        IReadOnlyList<string> PatternNames);
}
