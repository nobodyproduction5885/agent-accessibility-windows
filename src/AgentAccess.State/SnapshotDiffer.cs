using AgentAccess.Core;

namespace AgentAccess.State;

public sealed class SnapshotDiffer : IUiSnapshotDiffer
{
    public UiSnapshotDiff Diff(UiSnapshot? previous, UiSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (previous is null)
        {
            return new UiSnapshotDiff(
                null,
                current.Id,
                current.Elements.Select(element => element.Id).Order(StringComparer.Ordinal).ToArray(),
                Array.Empty<string>(),
                Array.Empty<UiElementChange>(),
                null,
                current.FocusedElementId,
                WindowChanged: true);
        }

        var windowChanged = previous.Window.NativeWindowHandle != current.Window.NativeWindowHandle
            || previous.Window.ProcessId != current.Window.ProcessId;
        var oldMap = previous.Elements.ToDictionary(element => element.Id, StringComparer.Ordinal);
        var newMap = current.Elements.ToDictionary(element => element.Id, StringComparer.Ordinal);

        var added = newMap.Keys
            .Except(oldMap.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var removed = oldMap.Keys
            .Except(newMap.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var changed = new List<UiElementChange>();

        foreach (var id in oldMap.Keys.Intersect(newMap.Keys, StringComparer.Ordinal))
        {
            var before = oldMap[id];
            var after = newMap[id];
            var fields = Compare(before, after);
            if (fields.Count > 0)
            {
                changed.Add(new UiElementChange(id, after.Role, after.Name, fields));
            }
        }

        return new UiSnapshotDiff(
            previous.Id,
            current.Id,
            added,
            removed,
            changed.OrderBy(change => change.ElementId, StringComparer.Ordinal).ToArray(),
            previous.FocusedElementId,
            current.FocusedElementId,
            windowChanged);
    }

    private static IReadOnlyList<string> Compare(UiElement before, UiElement after)
    {
        var fields = new List<string>();

        AddIfDifferent(fields, "parentId", before.ParentId, after.ParentId);
        AddIfDifferent(fields, "role", before.Role, after.Role);
        AddIfDifferent(fields, "name", before.Name, after.Name);
        AddIfDifferent(fields, "value", before.Value, after.Value);
        AddIfDifferent(fields, "automationId", before.AutomationId, after.AutomationId);
        AddIfDifferent(fields, "className", before.ClassName, after.ClassName);
        AddIfDifferent(fields, "frameworkId", before.FrameworkId, after.FrameworkId);
        AddIfDifferent(fields, "localizedControlType", before.LocalizedControlType, after.LocalizedControlType);

        if (before.Bounds != after.Bounds) fields.Add("bounds");
        if (before.State != after.State) fields.Add("state");
        if (!before.SupportedPatterns.SequenceEqual(after.SupportedPatterns, StringComparer.Ordinal)) fields.Add("supportedPatterns");
        if (!before.SupportedActions.SequenceEqual(after.SupportedActions)) fields.Add("supportedActions");
        if (!before.Children.SequenceEqual(after.Children, StringComparer.Ordinal)) fields.Add("children");
        if (before.Depth != after.Depth) fields.Add("depth");
        if (before.ProcessId != after.ProcessId) fields.Add("processId");
        if (before.NativeWindowHandle != after.NativeWindowHandle) fields.Add("nativeWindowHandle");
        if (!before.RuntimeId.SequenceEqual(after.RuntimeId)) fields.Add("runtimeId");
        if (!string.Equals(before.Fingerprint, after.Fingerprint, StringComparison.Ordinal)) fields.Add("fingerprint");

        return fields;
    }

    private static void AddIfDifferent(List<string> fields, string field, string? before, string? after)
    {
        if (!string.Equals(before, after, StringComparison.Ordinal))
        {
            fields.Add(field);
        }
    }
}
