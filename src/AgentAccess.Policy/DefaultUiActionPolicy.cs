using System.Globalization;
using AgentAccess.Core;

namespace AgentAccess.Policy;

public sealed class DefaultUiActionPolicy : IUiActionPolicy
{
    private const int MaxValueLength = 4096;

    private static readonly string[] SensitiveTerms =
    [
        "delete", "remove", "uninstall", "purchase", "buy", "checkout", "send", "publish",
        "install", "reset", "format", "security", "password", "payment", "submit order",
        "transfer", "sign out", "log out", "close account", "factory reset"
    ];

    public UiPolicyDecision Evaluate(UiActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;

        if (!context.ActionsGloballyEnabled)
        {
            return Deny(UiActionRisk.Mutating,
                "Semantic actions are globally disabled. Set AGENTACCESS_ENABLE_ACTIONS=1 and configure a strong API token to enable them.");
        }

        if (!string.Equals(request.SchemaVersion, AgentAccessVersion.UiActionRequestSchema, StringComparison.Ordinal))
        {
            return Deny(UiActionRisk.Mutating,
                $"Unsupported action schema '{request.SchemaVersion}'. Expected '{AgentAccessVersion.UiActionRequestSchema}'.");
        }

        if (string.IsNullOrWhiteSpace(request.SnapshotId) || string.IsNullOrWhiteSpace(request.ElementId))
        {
            return Deny(UiActionRisk.Mutating, "snapshotId and elementId are required.");
        }

        if (context.Snapshot is null)
        {
            return Deny(UiActionRisk.Mutating, "The referenced snapshot is not available. Capture a fresh snapshot and retry.");
        }

        if (!string.Equals(request.SnapshotId, context.Snapshot.Id, StringComparison.Ordinal))
        {
            return Deny(UiActionRisk.Mutating,
                "The action is not bound to the supplied snapshot. Capture a fresh snapshot and use its snapshotId.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveRegistrySnapshotId))
        {
            return Deny(UiActionRisk.Mutating,
                "No live UIA registry is available for the referenced snapshot. Capture again before acting.");
        }

        if (!string.Equals(request.SnapshotId, context.ActiveRegistrySnapshotId, StringComparison.Ordinal))
        {
            return Deny(UiActionRisk.Mutating,
                "The referenced snapshot is stale because a newer UIA registry is active. Capture again before acting.");
        }

        if (context.Element is null)
        {
            return Deny(UiActionRisk.Mutating, "The target element is not present in the referenced snapshot.");
        }

        var element = context.Element;
        if (!string.Equals(request.ElementId, element.Id, StringComparison.Ordinal))
        {
            return Deny(UiActionRisk.Mutating, "The target element does not match the requested elementId.");
        }

        if (!element.State.Enabled)
        {
            return Deny(UiActionRisk.Reversible, "The target UI element reports that it is disabled.");
        }

        if (!element.SupportedActions.Contains(request.Action))
        {
            return Deny(UiActionRisk.Reversible,
                $"The target element did not advertise support for the '{request.Action}' semantic action in this snapshot.");
        }

        var validationFailure = ValidateActionInput(request, element);
        if (validationFailure is not null)
        {
            return validationFailure;
        }

        var risk = RiskFor(request.Action, element);
        if (risk == UiActionRisk.Sensitive)
        {
            return request.Confirmed
                ? Allow(risk, "Sensitive action explicitly confirmed by the caller after user authorization.")
                : Confirm(risk,
                    "The target appears sensitive. Repeat with confirmed=true only after explicit user authorization.");
        }

        if (risk == UiActionRisk.Mutating)
        {
            return request.Confirmed
                ? Allow(risk, "Mutating action explicitly confirmed by the caller after user authorization.")
                : Confirm(risk,
                    "This action can change application state. Repeat with confirmed=true only after authorization.");
        }

        return Allow(risk, "Low-risk semantic navigation action.");
    }

    private static UiPolicyDecision? ValidateActionInput(UiActionRequest request, UiElement element)
    {
        switch (request.Action)
        {
            case UiActionKind.SetValue:
                if (request.Value is null)
                {
                    return Deny(UiActionRisk.Mutating, "SetValue requires a value.");
                }

                if (request.Value.Length > MaxValueLength)
                {
                    return Deny(UiActionRisk.Mutating, $"SetValue is limited to {MaxValueLength} characters.");
                }

                if (element.State.ReadOnly)
                {
                    return Deny(UiActionRisk.Mutating, "The target value is read-only.");
                }

                break;

            case UiActionKind.SetRangeValue:
                if (request.Value is null
                    || !double.TryParse(request.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rangeValue)
                    || !double.IsFinite(rangeValue))
                {
                    return Deny(UiActionRisk.Mutating,
                        "SetRangeValue requires a finite invariant-culture number in value.");
                }

                if (element.State.ReadOnly)
                {
                    return Deny(UiActionRisk.Mutating, "The target range is read-only.");
                }

                if ((element.State.RangeMinimum is double minimum && rangeValue < minimum)
                    || (element.State.RangeMaximum is double maximum && rangeValue > maximum))
                {
                    return Deny(UiActionRisk.Mutating,
                        $"The requested range value is outside [{element.State.RangeMinimum}, {element.State.RangeMaximum}].");
                }

                break;

            case UiActionKind.Toggle:
                if (request.Value is null
                    || !TryParseToggleState(request.Value, out _))
                {
                    return Deny(UiActionRisk.Mutating,
                        "Toggle requires a deterministic target value: on, off, or indeterminate.");
                }

                break;

            default:
                if (request.Value is not null)
                {
                    return Deny(RiskFor(request.Action, element),
                        $"The '{request.Action}' action does not accept a value.");
                }

                break;
        }

        return null;
    }

    public static bool TryParseToggleState(string value, out UiToggleState state)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "on":
                state = UiToggleState.On;
                return true;
            case "off":
                state = UiToggleState.Off;
                return true;
            case "indeterminate":
                state = UiToggleState.Indeterminate;
                return true;
            default:
                state = default;
                return false;
        }
    }

    private static UiActionRisk RiskFor(UiActionKind action, UiElement element)
    {
        var baseRisk = action switch
        {
            UiActionKind.Focus or UiActionKind.Expand or UiActionKind.Collapse
                or UiActionKind.ScrollForward or UiActionKind.ScrollBackward or UiActionKind.Select
                => UiActionRisk.Reversible,
            UiActionKind.Invoke or UiActionKind.SetValue or UiActionKind.SetRangeValue or UiActionKind.Toggle
                => UiActionRisk.Mutating,
            _ => UiActionRisk.Mutating
        };

        return baseRisk == UiActionRisk.Mutating
            && (element.State.Password || LooksSensitive(element))
                ? UiActionRisk.Sensitive
                : baseRisk;
    }

    private static bool LooksSensitive(UiElement element)
    {
        var haystack = $"{element.Name} {element.AutomationId} {element.LocalizedControlType} {element.ClassName}";
        return SensitiveTerms.Any(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    private static UiPolicyDecision Allow(UiActionRisk risk, string reason) =>
        new(UiPolicyDecisionKind.Allow, risk, reason);

    private static UiPolicyDecision Confirm(UiActionRisk risk, string reason) =>
        new(UiPolicyDecisionKind.RequireConfirmation, risk, reason);

    private static UiPolicyDecision Deny(UiActionRisk risk, string reason) =>
        new(UiPolicyDecisionKind.Deny, risk, reason);
}
