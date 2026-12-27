using AgentAccess.Core;

namespace AgentAccess.DeveloperView;

public enum AgentViewDiagnosticSeverity
{
    Information,
    Warning,
    Error
}

public enum AgentViewDiagnosticCategory
{
    Naming,
    Identity,
    Focus,
    State,
    Action,
    Bounds,
    Provider,
    Truncation,
    Structure,
    Privacy,
    Generation
}

public sealed record AgentViewDiagnostic(
    string Code,
    AgentViewDiagnosticCategory Category,
    AgentViewDiagnosticSeverity Severity,
    string Message,
    string? ElementId = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record AgentViewFilter(
    string? SearchText = null,
    string? Role = null,
    bool? Enabled = null,
    bool? Focused = null,
    bool? KeyboardFocusable = null,
    bool? Selected = null,
    bool? Offscreen = null,
    bool? HasName = null,
    bool? HasAutomationId = null,
    string? Pattern = null,
    UiActionKind? Action = null,
    string? DiagnosticCode = null,
    bool ChangedOnly = false,
    int MaxNodes = 5000);

public sealed record AgentViewTreeNode(
    string ElementId,
    string? ParentId,
    string Role,
    string Name,
    string AutomationId,
    string ClassName,
    int Depth,
    UiElementState State,
    IReadOnlyList<UiActionKind> SupportedActions,
    IReadOnlyList<string> SupportedPatterns,
    IReadOnlyList<AgentViewDiagnostic> Diagnostics,
    IReadOnlyList<AgentViewTreeNode> Children);

public sealed record AgentViewTreeResult(
    IReadOnlyList<AgentViewTreeNode> Roots,
    int TotalElements,
    int MatchedElements,
    int VisibleElements,
    bool Truncated,
    string SnapshotId);

public enum AgentViewSnapshotChangeKind
{
    Added,
    Removed,
    Changed
}

public sealed record AgentViewSnapshotChange(
    string ElementId,
    AgentViewSnapshotChangeKind Kind,
    IReadOnlyList<string> Fields);

public sealed record AgentViewSnapshotComparison(
    string SnapshotAId,
    string SnapshotBId,
    bool WorkerGenerationChanged,
    IReadOnlyList<AgentViewSnapshotChange> Changes,
    int Added,
    int Removed,
    int Changed,
    bool Truncated);

public sealed record AgentViewExportOptions(
    bool IncludeElementNames = false,
    bool IncludeElementValues = false,
    int MaxElements = 5000,
    int MaxDiagnostics = 5000,
    int MaxChanges = 5000);

public sealed record AgentViewExportElement(
    string ElementId,
    string? ParentId,
    string Role,
    int Depth,
    UiElementState State,
    IReadOnlyList<string> SupportedPatterns,
    IReadOnlyList<UiActionKind> SupportedActions,
    UiBounds Bounds,
    bool HasName,
    bool HasValue,
    bool Password,
    string IdentityHash,
    string? Name,
    string? Value);

public sealed record AgentViewDiagnosticBundle(
    string ProductVersion,
    string SnapshotSchema,
    DateTimeOffset CreatedAtUtc,
    string TargetProcessName,
    string TargetIdentityHash,
    string SnapshotId,
    DateTimeOffset SnapshotCapturedAtUtc,
    int SnapshotElementCount,
    bool SnapshotTruncated,
    ProviderHealthSnapshot? ProviderHealth,
    IReadOnlyList<AgentViewExportElement> Elements,
    IReadOnlyList<AgentViewDiagnostic> Diagnostics,
    AgentViewSnapshotComparison? Comparison,
    IReadOnlyList<string> IncludedFields,
    IReadOnlyList<string> ExcludedFields,
    bool ExportTruncated,
    string SchemaVersion = "1.0");
