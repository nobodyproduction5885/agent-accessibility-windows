using System.Text.Json.Serialization;

namespace AgentAccess.Core;

public static class AgentAccessVersion
{
    public const string Product = "0.9.0-dev";
    public const string UiSnapshotSchema = "1.0";
    public const string UiActionRequestSchema = "1.0";
}

public sealed record UiBounds(double X, double Y, double Width, double Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public enum UiToggleState
{
    Off,
    On,
    Indeterminate
}

public enum UiExpandCollapseState
{
    Collapsed,
    Expanded,
    PartiallyExpanded,
    LeafNode
}

public sealed record UiElementState(
    bool Enabled,
    bool Offscreen,
    bool Focused,
    bool KeyboardFocusable,
    bool Password,
    bool ReadOnly,
    bool? Selected = null,
    UiToggleState? ToggleState = null,
    UiExpandCollapseState? ExpandCollapseState = null,
    double? RangeValue = null,
    double? RangeMinimum = null,
    double? RangeMaximum = null,
    double? HorizontalScrollPercent = null,
    double? VerticalScrollPercent = null);

public sealed record UiElement(
    string Id,
    string? ParentId,
    string Role,
    string Name,
    string? Value,
    string AutomationId,
    string ClassName,
    string FrameworkId,
    string LocalizedControlType,
    UiBounds Bounds,
    UiElementState State,
    IReadOnlyList<string> SupportedPatterns,
    IReadOnlyList<UiActionKind> SupportedActions,
    IReadOnlyList<string> Children,
    int Depth,
    int ProcessId,
    long NativeWindowHandle,
    IReadOnlyList<int> RuntimeId,
    string Fingerprint);

public sealed record UiWindowCandidate(
    long NativeWindowHandle,
    int ProcessId,
    string? ProcessName,
    string Title,
    int ZOrder = 0);

public sealed record UiWindow(
    string ElementId,
    string Title,
    int ProcessId,
    string? ProcessName,
    long NativeWindowHandle);

public sealed record UiSnapshot(
    string Id,
    DateTimeOffset CapturedAtUtc,
    UiWindow Window,
    string? FocusedElementId,
    IReadOnlyList<UiElement> Elements,
    bool Truncated,
    int MaxDepth,
    int MaxElements,
    string SchemaVersion = AgentAccessVersion.UiSnapshotSchema)
{
    public UiElement? Find(string elementId) =>
        Elements.FirstOrDefault(e =>
            string.Equals(e.Id, elementId, StringComparison.Ordinal));
}

public sealed record UiElementChange(
    string ElementId,
    string Role,
    string Name,
    IReadOnlyList<string> Fields);

public sealed record UiSnapshotDiff(
    string? FromSnapshotId,
    string ToSnapshotId,
    IReadOnlyList<string> AddedElementIds,
    IReadOnlyList<string> RemovedElementIds,
    IReadOnlyList<UiElementChange> ChangedElements,
    string? PreviousFocusedElementId,
    string? CurrentFocusedElementId,
    bool WindowChanged = false)
{
    public bool HasChanges => WindowChanged
        || AddedElementIds.Count > 0
        || RemovedElementIds.Count > 0
        || ChangedElements.Count > 0
        || !string.Equals(
            PreviousFocusedElementId,
            CurrentFocusedElementId,
            StringComparison.Ordinal);
}

public enum UiActionKind
{
    Focus,
    Invoke,
    SetValue,
    SetRangeValue,
    Toggle,
    Select,
    Expand,
    Collapse,
    ScrollForward,
    ScrollBackward
}

public sealed record UiActionRequest(
    [property: JsonRequired] string SnapshotId,
    [property: JsonRequired] string ElementId,
    [property: JsonRequired] UiActionKind Action,
    string? Value = null,
    [property: JsonRequired] bool Confirmed = false,
    [property: JsonRequired] string SchemaVersion =
        AgentAccessVersion.UiActionRequestSchema);

public sealed record UiActionResult(
    bool Succeeded,
    string SnapshotId,
    string ElementId,
    UiActionKind Action,
    string Message,
    string? ErrorCode = null);

public enum UiActionRisk
{
    Reversible,
    Mutating,
    Sensitive
}

public enum UiPolicyDecisionKind
{
    Allow,
    RequireConfirmation,
    Deny
}

public sealed record UiPolicyDecision(
    UiPolicyDecisionKind Decision,
    UiActionRisk Risk,
    string Reason);

public sealed record UiActionContext(
    bool ActionsGloballyEnabled,
    UiActionRequest Request,
    UiSnapshot? Snapshot,
    UiElement? Element,
    string? ActiveRegistrySnapshotId = null);
