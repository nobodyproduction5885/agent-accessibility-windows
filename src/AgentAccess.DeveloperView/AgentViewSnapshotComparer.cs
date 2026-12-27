using AgentAccess.Core;

namespace AgentAccess.DeveloperView;

public static class AgentViewSnapshotComparer
{
    public static AgentViewSnapshotComparison Compare(
        UiSnapshot snapshotA,
        UiSnapshot snapshotB,
        ProviderSnapshotMetadata? metadataA = null,
        ProviderSnapshotMetadata? metadataB = null,
        int maximumChanges = 5000)
    {
        ArgumentNullException.ThrowIfNull(snapshotA);
        ArgumentNullException.ThrowIfNull(snapshotB);
        var maximum = Math.Clamp(maximumChanges, 1, 50_000);
        var left = snapshotA.Elements
            .GroupBy(element => element.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var right = snapshotB.Elements
            .GroupBy(element => element.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var leftOrder = snapshotA.Elements
            .Select((element, index) => (element.Id, index))
            .ToDictionary(item => item.Id, item => item.index, StringComparer.Ordinal);
        var rightOrder = snapshotB.Elements
            .Select((element, index) => (element.Id, index))
            .ToDictionary(item => item.Id, item => item.index, StringComparer.Ordinal);
        var changes = new List<AgentViewSnapshotChange>();
        var added = 0;
        var removed = 0;
        var changed = 0;

        foreach (var id in right.Keys.Except(left.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal))
        {
            added++;
            Add(changes, maximum, new AgentViewSnapshotChange(
                id,
                AgentViewSnapshotChangeKind.Added,
                ["element"]));
        }

        foreach (var id in left.Keys.Except(right.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal))
        {
            removed++;
            Add(changes, maximum, new AgentViewSnapshotChange(
                id,
                AgentViewSnapshotChangeKind.Removed,
                ["element"]));
        }

        foreach (var id in left.Keys.Intersect(right.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal))
        {
            var fields = ChangedFields(
                left[id],
                right[id],
                leftOrder[id],
                rightOrder[id]);
            if (fields.Count == 0)
            {
                continue;
            }

            changed++;
            Add(changes, maximum, new AgentViewSnapshotChange(
                id,
                AgentViewSnapshotChangeKind.Changed,
                fields));
        }

        var generationChanged = metadataA is not null
            && metadataB is not null
            && metadataA.Generation != metadataB.Generation;
        if (generationChanged)
        {
            changed++;
            Add(changes, maximum, new AgentViewSnapshotChange(
                snapshotB.Window.ElementId,
                AgentViewSnapshotChangeKind.Changed,
                ["providerGeneration"]));
        }

        return new AgentViewSnapshotComparison(
            snapshotA.Id,
            snapshotB.Id,
            generationChanged,
            changes,
            added,
            removed,
            changed,
            changes.Count < added + removed + changed);
    }

    private static IReadOnlyList<string> ChangedFields(
        UiElement left,
        UiElement right,
        int leftOrder,
        int rightOrder)
    {
        var fields = new List<string>();
        AddIf(fields, "parent", left.ParentId, right.ParentId);
        if (leftOrder != rightOrder) fields.Add("order");
        AddIf(fields, "role", left.Role, right.Role);
        AddIf(fields, "name", left.Name, right.Name);
        AddIf(fields, "value", left.Value, right.Value);
        AddIf(fields, "automationId", left.AutomationId, right.AutomationId);
        AddIf(fields, "class", left.ClassName, right.ClassName);
        AddIf(fields, "framework", left.FrameworkId, right.FrameworkId);
        AddIf(fields, "localizedControlType", left.LocalizedControlType, right.LocalizedControlType);
        AddIf(fields, "bounds", left.Bounds, right.Bounds);
        AddIf(fields, "state", left.State, right.State);
        AddSequenceIf(fields, "patterns", left.SupportedPatterns, right.SupportedPatterns);
        AddSequenceIf(fields, "actions", left.SupportedActions, right.SupportedActions);
        AddSequenceIf(fields, "children", left.Children, right.Children);
        AddIf(fields, "fingerprint", left.Fingerprint, right.Fingerprint);
        return fields;
    }

    private static void Add(
        ICollection<AgentViewSnapshotChange> output,
        int maximum,
        AgentViewSnapshotChange change)
    {
        if (output.Count < maximum)
        {
            output.Add(change);
        }
    }

    private static void AddIf<T>(
        ICollection<string> fields,
        string name,
        T left,
        T right)
    {
        if (!EqualityComparer<T>.Default.Equals(left, right))
        {
            fields.Add(name);
        }
    }

    private static void AddSequenceIf<T>(
        ICollection<string> fields,
        string name,
        IReadOnlyList<T> left,
        IReadOnlyList<T> right)
    {
        if (!left.SequenceEqual(right))
        {
            fields.Add(name);
        }
    }
}
