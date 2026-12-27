using AgentAccess.Core;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation;

public static class SnapshotEvidenceExtractor
{
    public static SnapshotEvaluationEvidence Extract(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var elements = snapshot.Elements ?? [];
        var ids = elements
            .Select(value => value.Id)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToHashSet(StringComparer.Ordinal);
        var fingerprintCounts = elements
            .Where(value => !string.IsNullOrWhiteSpace(value.Fingerprint))
            .GroupBy(value => value.Fingerprint, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        var eligibleNames = elements.Count(IsNameEligible);
        var named = elements.Count(value =>
            IsNameEligible(value) && !string.IsNullOrWhiteSpace(value.Name));
        var knownRoles = elements.Count(value =>
            !string.IsNullOrWhiteSpace(value.Role)
            && !string.Equals(value.Role, "unknown", StringComparison.OrdinalIgnoreCase));
        var structured = elements.Count(value => HasValidStructure(value, ids));
        var stableIdentity = elements.Count(value =>
            !string.IsNullOrWhiteSpace(value.Id)
            && !string.IsNullOrWhiteSpace(value.Fingerprint)
            && fingerprintCounts.TryGetValue(value.Fingerprint, out var count)
            && count == 1);
        var duplicateIdentity = elements.Count(value =>
            !string.IsNullOrWhiteSpace(value.Fingerprint)
            && fingerprintCounts.TryGetValue(value.Fingerprint, out var count)
            && count > 1);

        var stateful = elements.Count(IsStateEligible);
        var stateEvidence = elements.Count(value =>
            IsStateEligible(value) && value.State is not null);
        var valueEligible = elements.Count(IsValueEligible);
        var valueEvidence = elements.Count(value =>
            IsValueEligible(value)
            && (value.State.Password || value.Value is not null));
        var interactive = elements.Count(IsInteractive);
        var interactiveWithActions = elements.Count(value =>
            IsInteractive(value) && value.SupportedActions.Count > 0);
        var focusable = elements.Count(value => value.State.KeyboardFocusable);
        var focusEvidence = elements.Count(value =>
            value.State.KeyboardFocusable
            && (value.State.Focused
                || value.SupportedActions.Contains(UiActionKind.Focus)));
        var relationshipEligible = elements.Count(value =>
            value.ParentId is not null || value.Children.Count > 0);
        var relationshipEvidence = elements.Count(value =>
            (value.ParentId is not null || value.Children.Count > 0)
            && HasValidRelationships(value, ids));
        var customSurfaces = elements.Count(IsCustomSurface);
        var emptyBounds = elements.Count(value => value.Bounds.IsEmpty);
        var passwordElements = elements.Count(value => value.State.Password);
        var passwordExposure = elements.Count(value =>
            value.State.Password && !string.IsNullOrEmpty(value.Value));
        var legacySignals = elements.Count(value =>
            string.Equals(value.FrameworkId, "Win32", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value.FrameworkId, "MSAA", StringComparison.OrdinalIgnoreCase));

        return new SnapshotEvaluationEvidence(
            elements.Count,
            eligibleNames,
            named,
            knownRoles,
            structured,
            stableIdentity,
            duplicateIdentity,
            stateful,
            stateEvidence,
            valueEligible,
            valueEvidence,
            interactive,
            interactiveWithActions,
            focusable,
            focusEvidence,
            relationshipEligible,
            relationshipEvidence,
            customSurfaces,
            emptyBounds,
            passwordElements,
            passwordExposure,
            legacySignals,
            snapshot.Truncated);
    }

    private static bool IsNameEligible(UiElement element) =>
        !string.Equals(element.Role, "separator", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(element.Role, "group", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(element.Role, "pane", StringComparison.OrdinalIgnoreCase);

    private static bool IsStateEligible(UiElement element) =>
        IsInteractive(element)
        || element.State.Selected is not null
        || element.State.ToggleState is not null
        || element.State.ExpandCollapseState is not null
        || element.State.RangeValue is not null
        || element.State.ReadOnly;

    private static bool IsValueEligible(UiElement element) =>
        element.SupportedActions.Contains(UiActionKind.SetValue)
        || element.SupportedActions.Contains(UiActionKind.SetRangeValue)
        || element.SupportedPatterns.Any(value =>
            string.Equals(value, "Value", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "RangeValue", StringComparison.OrdinalIgnoreCase));

    private static bool IsInteractive(UiElement element) =>
        element.State.KeyboardFocusable || element.SupportedActions.Count > 0;

    private static bool HasValidStructure(
        UiElement element,
        IReadOnlySet<string> ids) =>
        element.Depth == 0
            ? element.ParentId is null
            : element.ParentId is not null && ids.Contains(element.ParentId);

    private static bool HasValidRelationships(
        UiElement element,
        IReadOnlySet<string> ids)
    {
        if (element.ParentId is not null && !ids.Contains(element.ParentId))
        {
            return false;
        }
        return element.Children.All(ids.Contains);
    }

    private static bool IsCustomSurface(UiElement element) =>
        string.Equals(element.Role, "custom", StringComparison.OrdinalIgnoreCase)
        || string.Equals(element.Role, "unknown", StringComparison.OrdinalIgnoreCase)
        || string.IsNullOrWhiteSpace(element.FrameworkId);
}

public static class ObservationEvidenceExtractor
{
    public static ObservationEvaluationEvidence Extract(
        UiObservationSessionStatus status,
        IReadOnlyList<UiObservationEvent> events,
        long expectedSemanticChanges = 0)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(events);
        var observedChanges = events.LongCount(value =>
            value.Changes is not null
            && (value.Changes.AddedElements > 0
                || value.Changes.RemovedElements > 0
                || value.Changes.ChangedElements > 0
                || value.Changes.FocusChanged
                || value.Changes.WindowChanged));
        var generationLosses = events.LongCount(value =>
            value.Kind == UiObservationEventKind.ProviderGenerationLost);

        return new ObservationEvaluationEvidence(
            status.Metrics.SignalsReceived,
            status.Metrics.SignalsCoalesced,
            status.Metrics.SignalsDropped,
            status.Metrics.CapturesAttempted,
            status.Metrics.CapturesSucceeded,
            status.Metrics.CapturesFailed,
            status.Metrics.CapturesTimedOut,
            expectedSemanticChanges,
            Math.Min(expectedSemanticChanges, observedChanges),
            Math.Max(0, observedChanges - expectedSemanticChanges),
            generationLosses);
    }
}
