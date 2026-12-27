using AgentAccess.Core;

namespace AgentAccess.DeveloperView;

public static class AgentViewTreeBuilder
{
    public static AgentViewTreeResult Build(
        UiSnapshot snapshot,
        IReadOnlyList<AgentViewDiagnostic> diagnostics,
        AgentViewFilter? filter = null,
        IReadOnlySet<string>? changedElementIds = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(diagnostics);
        filter ??= new AgentViewFilter();
        var maximum = Math.Clamp(filter.MaxNodes, 1, 50_000);
        var byId = snapshot.Elements
            .GroupBy(element => element.Id, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.First(),
                StringComparer.Ordinal);
        var diagnosticLookup = diagnostics
            .Where(item => item.ElementId is not null)
            .GroupBy(item => item.ElementId!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<AgentViewDiagnostic>)group.ToArray(),
                StringComparer.Ordinal);

        var directMatches = snapshot.Elements
            .Where(element => Matches(
                element,
                diagnosticLookup.GetValueOrDefault(element.Id)
                    ?? Array.Empty<AgentViewDiagnostic>(),
                filter,
                changedElementIds))
            .Select(element => element.Id)
            .ToHashSet(StringComparer.Ordinal);
        var visibleIds = new HashSet<string>(directMatches, StringComparer.Ordinal);
        foreach (var id in directMatches.ToArray())
        {
            var cursor = byId.GetValueOrDefault(id)?.ParentId;
            var safety = 0;
            while (cursor is not null
                && safety++ <= snapshot.Elements.Count
                && visibleIds.Add(cursor))
            {
                cursor = byId.GetValueOrDefault(cursor)?.ParentId;
            }
        }

        var roots = snapshot.Elements
            .Where(element => element.ParentId is null
                || !byId.ContainsKey(element.ParentId))
            .ToArray();
        if (roots.Length == 0 && snapshot.Elements.Count > 0)
        {
            roots = [snapshot.Elements[0]];
        }

        var output = new List<AgentViewTreeNode>();
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var root in roots)
        {
            var node = BuildNode(
                root,
                byId,
                diagnosticLookup,
                visibleIds,
                emitted,
                new HashSet<string>(StringComparer.Ordinal),
                maximum,
                ref count);
            if (node is not null)
            {
                output.Add(node);
            }
        }

        foreach (var element in snapshot.Elements)
        {
            if (count >= maximum)
            {
                break;
            }

            if (visibleIds.Contains(element.Id)
                && !emitted.Contains(element.Id))
            {
                var node = BuildNode(
                    element,
                    byId,
                    diagnosticLookup,
                    visibleIds,
                    emitted,
                    new HashSet<string>(StringComparer.Ordinal),
                    maximum,
                    ref count);
                if (node is not null)
                {
                    output.Add(node);
                }
            }
        }

        return new AgentViewTreeResult(
            output,
            snapshot.Elements.Count,
            directMatches.Count,
            count,
            count < visibleIds.Count,
            snapshot.Id);
    }

    private static AgentViewTreeNode? BuildNode(
        UiElement element,
        IReadOnlyDictionary<string, UiElement> byId,
        IReadOnlyDictionary<string, IReadOnlyList<AgentViewDiagnostic>> diagnostics,
        IReadOnlySet<string> visibleIds,
        ISet<string> emitted,
        ISet<string> path,
        int maximum,
        ref int count)
    {
        if (!visibleIds.Contains(element.Id)
            || emitted.Contains(element.Id)
            || count >= maximum
            || !path.Add(element.Id))
        {
            return null;
        }

        emitted.Add(element.Id);
        count++;
        var children = new List<AgentViewTreeNode>();
        foreach (var childId in element.Children)
        {
            if (count >= maximum)
            {
                break;
            }

            if (byId.TryGetValue(childId, out var child))
            {
                var node = BuildNode(
                    child,
                    byId,
                    diagnostics,
                    visibleIds,
                    emitted,
                    new HashSet<string>(path, StringComparer.Ordinal),
                    maximum,
                    ref count);
                if (node is not null)
                {
                    children.Add(node);
                }
            }
        }

        return new AgentViewTreeNode(
            element.Id,
            element.ParentId,
            element.Role,
            element.Name,
            element.AutomationId,
            element.ClassName,
            element.Depth,
            element.State,
            element.SupportedActions,
            element.SupportedPatterns,
            diagnostics.GetValueOrDefault(element.Id)
                ?? Array.Empty<AgentViewDiagnostic>(),
            children);
    }

    private static bool Matches(
        UiElement element,
        IReadOnlyList<AgentViewDiagnostic> diagnostics,
        AgentViewFilter filter,
        IReadOnlySet<string>? changedElementIds)
    {
        if (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            var text = filter.SearchText.Trim();
            if (!element.Id.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !element.Role.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !element.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !element.AutomationId.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !element.ClassName.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !(element.Value?.Contains(
                    text,
                    StringComparison.OrdinalIgnoreCase) ?? false))
            {
                return false;
            }
        }

        return (string.IsNullOrWhiteSpace(filter.Role)
                || string.Equals(
                    filter.Role,
                    element.Role,
                    StringComparison.OrdinalIgnoreCase))
            && (filter.Enabled is null
                || element.State.Enabled == filter.Enabled)
            && (filter.Focused is null
                || element.State.Focused == filter.Focused)
            && (filter.KeyboardFocusable is null
                || element.State.KeyboardFocusable
                    == filter.KeyboardFocusable)
            && (filter.Selected is null
                || element.State.Selected == filter.Selected)
            && (filter.Offscreen is null
                || element.State.Offscreen == filter.Offscreen)
            && (filter.HasName is null
                || !string.IsNullOrWhiteSpace(element.Name)
                    == filter.HasName)
            && (filter.HasAutomationId is null
                || !string.IsNullOrWhiteSpace(element.AutomationId)
                    == filter.HasAutomationId)
            && (string.IsNullOrWhiteSpace(filter.Pattern)
                || element.SupportedPatterns.Contains(
                    filter.Pattern,
                    StringComparer.OrdinalIgnoreCase))
            && (filter.Action is null
                || element.SupportedActions.Contains(filter.Action.Value))
            && (string.IsNullOrWhiteSpace(filter.DiagnosticCode)
                || diagnostics.Any(item => string.Equals(
                    item.Code,
                    filter.DiagnosticCode,
                    StringComparison.OrdinalIgnoreCase)))
            && (!filter.ChangedOnly
                || changedElementIds?.Contains(element.Id) == true);
    }
}
