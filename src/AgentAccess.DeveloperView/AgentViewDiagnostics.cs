using AgentAccess.Core;

namespace AgentAccess.DeveloperView;

public static class AgentViewDiagnostics
{
    private static readonly HashSet<string> InteractiveRoles = new(
        [
            "button",
            "checkbox",
            "combobox",
            "edit",
            "hyperlink",
            "listitem",
            "menuitem",
            "radiobutton",
            "slider",
            "spinner",
            "tabitem",
            "treeitem"
        ],
        StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<AgentViewDiagnostic> Analyze(
        UiSnapshot snapshot,
        ProviderSnapshotMetadata? providerMetadata = null,
        ProviderHealthSnapshot? providerHealth = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var diagnostics = new List<AgentViewDiagnostic>();
        var byId = new Dictionary<string, UiElement>(StringComparer.Ordinal);
        foreach (var element in snapshot.Elements)
        {
            if (!byId.TryAdd(element.Id, element))
            {
                diagnostics.Add(new AgentViewDiagnostic(
                    "DUPLICATE_ELEMENT_ID",
                    AgentViewDiagnosticCategory.Identity,
                    AgentViewDiagnosticSeverity.Error,
                    "The snapshot contains a duplicate element identifier.",
                    element.Id));
            }
        }

        var focused = snapshot.Elements
            .Where(element => element.State.Focused)
            .Take(3)
            .ToArray();
        if (focused.Length > 1)
        {
            diagnostics.Add(new AgentViewDiagnostic(
                "FOCUS_AMBIGUOUS",
                AgentViewDiagnosticCategory.Focus,
                AgentViewDiagnosticSeverity.Warning,
                "More than one element reports keyboard focus."));
        }
        else if (snapshot.FocusedElementId is not null
            && !byId.ContainsKey(snapshot.FocusedElementId))
        {
            diagnostics.Add(new AgentViewDiagnostic(
                "FOCUS_REFERENCE_MISSING",
                AgentViewDiagnosticCategory.Focus,
                AgentViewDiagnosticSeverity.Warning,
                "The focused-element reference does not exist in the snapshot."));
        }

        foreach (var element in snapshot.Elements)
        {
            var interactive = element.SupportedActions.Count > 0
                || element.State.KeyboardFocusable
                || InteractiveRoles.Contains(element.Role);
            if (interactive && string.IsNullOrWhiteSpace(element.Name))
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "INTERACTIVE_NAME_MISSING",
                    AgentViewDiagnosticCategory.Naming,
                    AgentViewDiagnosticSeverity.Warning,
                    "An interactive element has no accessible name."));
            }

            if (interactive && string.IsNullOrWhiteSpace(element.AutomationId))
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "AUTOMATION_ID_BLANK",
                    AgentViewDiagnosticCategory.Identity,
                    AgentViewDiagnosticSeverity.Information,
                    "An interactive element has a blank Automation ID."));
            }

            if (interactive
                && element.State.Enabled
                && element.SupportedActions.Count == 0)
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "INTERACTIVE_ACTION_MISSING",
                    AgentViewDiagnosticCategory.Action,
                    AgentViewDiagnosticSeverity.Warning,
                    "An enabled interactive element exposes no normalized semantic action."));
            }

            if (element.State.Password && element.Value is not null)
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "PASSWORD_VALUE_PRESENT",
                    AgentViewDiagnosticCategory.Privacy,
                    AgentViewDiagnosticSeverity.Error,
                    "A password element contains a value and violates the redaction boundary."));
            }

            if (element.State.Offscreen && !element.Bounds.IsEmpty)
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "OFFSCREEN_BOUNDS_PRESENT",
                    AgentViewDiagnosticCategory.Bounds,
                    AgentViewDiagnosticSeverity.Information,
                    "An element reports offscreen while retaining non-empty bounds."));
            }

            if (element.State.RangeValue is double value
                && (element.State.RangeMinimum is not double minimum
                    || element.State.RangeMaximum is not double maximum
                    || !double.IsFinite(value)
                    || !double.IsFinite(minimum)
                    || !double.IsFinite(maximum)
                    || minimum > maximum
                    || value < minimum
                    || value > maximum))
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "RANGE_STATE_INVALID",
                    AgentViewDiagnosticCategory.State,
                    AgentViewDiagnosticSeverity.Warning,
                    "The normalized range state is incomplete or inconsistent."));
            }

            if (element.ParentId is { } parentId
                && !byId.ContainsKey(parentId))
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "PARENT_REFERENCE_MISSING",
                    AgentViewDiagnosticCategory.Structure,
                    AgentViewDiagnosticSeverity.Error,
                    "The element references a parent that is absent from the snapshot."));
            }

            foreach (var childId in element.Children)
            {
                if (!byId.TryGetValue(childId, out var child))
                {
                    diagnostics.Add(ElementDiagnostic(
                        element,
                        "CHILD_REFERENCE_MISSING",
                        AgentViewDiagnosticCategory.Structure,
                        AgentViewDiagnosticSeverity.Error,
                        "The element references a child that is absent from the snapshot."));
                }
                else if (!string.Equals(
                    child.ParentId,
                    element.Id,
                    StringComparison.Ordinal))
                {
                    diagnostics.Add(ElementDiagnostic(
                        child,
                        "CHILD_PARENT_MISMATCH",
                        AgentViewDiagnosticCategory.Structure,
                        AgentViewDiagnosticSeverity.Warning,
                        "A child and parent disagree about their relationship."));
                }
            }

            if (interactive
                && string.IsNullOrWhiteSpace(element.AutomationId)
                && element.RuntimeId.Count == 0)
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "IDENTITY_WEAK",
                    AgentViewDiagnosticCategory.Identity,
                    AgentViewDiagnosticSeverity.Warning,
                    "The element has weak session identity inputs."));
            }

            if ((string.Equals(element.Role, "custom", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(element.Role, "pane", StringComparison.OrdinalIgnoreCase))
                && element.Children.Count == 0
                && element.SupportedActions.Count == 0
                && string.IsNullOrWhiteSpace(element.Name))
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "CUSTOM_SURFACE_EMPTY",
                    AgentViewDiagnosticCategory.Provider,
                    AgentViewDiagnosticSeverity.Warning,
                    "A custom surface exposes no useful semantic descendants."));
            }
        }

        foreach (var group in snapshot.Elements
            .Where(element => !string.IsNullOrWhiteSpace(element.AutomationId))
            .GroupBy(
                element => (element.ParentId, element.AutomationId),
                new ParentAutomationIdComparer())
            .Where(group => group.Count() > 1))
        {
            foreach (var element in group)
            {
                diagnostics.Add(ElementDiagnostic(
                    element,
                    "AUTOMATION_ID_DUPLICATE",
                    AgentViewDiagnosticCategory.Identity,
                    AgentViewDiagnosticSeverity.Warning,
                    "Comparable sibling elements share one Automation ID."));
            }
        }

        if (snapshot.Truncated)
        {
            diagnostics.Add(new AgentViewDiagnostic(
                "CAPTURE_TRUNCATED",
                AgentViewDiagnosticCategory.Truncation,
                AgentViewDiagnosticSeverity.Warning,
                "The semantic capture reached a configured bound."));
        }

        if (providerMetadata?.FailureCode is { } failureCode)
        {
            diagnostics.Add(new AgentViewDiagnostic(
                "PROVIDER_CAPTURE_FAILURE",
                AgentViewDiagnosticCategory.Provider,
                AgentViewDiagnosticSeverity.Warning,
                "The provider recorded a generic capture failure code.",
                Metadata: new Dictionary<string, string>
                {
                    ["failureCode"] = failureCode
                }));
        }

        if (providerHealth?.State is ProviderSupervisorState.Degraded
            or ProviderSupervisorState.Restarting
            or ProviderSupervisorState.Faulted)
        {
            diagnostics.Add(new AgentViewDiagnostic(
                "PROVIDER_HEALTH_DEGRADED",
                AgentViewDiagnosticCategory.Generation,
                providerHealth.State == ProviderSupervisorState.Faulted
                    ? AgentViewDiagnosticSeverity.Error
                    : AgentViewDiagnosticSeverity.Warning,
                "The isolated provider is not in the ready state.",
                Metadata: new Dictionary<string, string>
                {
                    ["state"] = providerHealth.State.ToString(),
                    ["failureCode"] = providerHealth.LastFailureCode
                        ?? "none"
                }));
        }

        return diagnostics
            .OrderByDescending(item => item.Severity)
            .ThenBy(item => item.Code, StringComparer.Ordinal)
            .ThenBy(item => item.ElementId, StringComparer.Ordinal)
            .ToArray();
    }

    private static AgentViewDiagnostic ElementDiagnostic(
        UiElement element,
        string code,
        AgentViewDiagnosticCategory category,
        AgentViewDiagnosticSeverity severity,
        string message) =>
        new(code, category, severity, message, element.Id);

    private sealed class ParentAutomationIdComparer :
        IEqualityComparer<(string? ParentId, string AutomationId)>
    {
        public bool Equals(
            (string? ParentId, string AutomationId) left,
            (string? ParentId, string AutomationId) right) =>
            string.Equals(
                left.ParentId,
                right.ParentId,
                StringComparison.Ordinal)
            && string.Equals(
                left.AutomationId,
                right.AutomationId,
                StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(
            (string? ParentId, string AutomationId) value) =>
            HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(value.ParentId ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(
                    value.AutomationId));
    }
}
