using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public static class UiActionPostconditionEvaluator
{
    public static UiActionPostconditionResult Evaluate(
        UiActionPostcondition? expected,
        UiSnapshot? snapshot,
        UiElement? preActionElement)
    {
        if (expected is null)
        {
            return new UiActionPostconditionResult(
                Evaluated: false,
                Satisfied: true,
                Array.Empty<string>());
        }

        if (snapshot is null || preActionElement is null)
        {
            return new UiActionPostconditionResult(
                Evaluated: true,
                Satisfied: false,
                new[] { "element" },
                "POSTCONDITION_TARGET_UNAVAILABLE",
                "The post-action target could not be resolved.");
        }

        if (!double.IsFinite(expected.RangeTolerance)
            || expected.RangeTolerance < 0
            || expected.RangeTolerance > 1_000_000)
        {
            return new UiActionPostconditionResult(
                Evaluated: true,
                Satisfied: false,
                new[] { "rangeTolerance" },
                "INVALID_POSTCONDITION",
                "RangeTolerance must be finite and non-negative.");
        }

        var element = snapshot.Find(preActionElement.Id);
        if (element is null
            && !string.IsNullOrWhiteSpace(preActionElement.AutomationId))
        {
            var candidates = snapshot.Elements
                .Where(candidate =>
                    string.Equals(
                        candidate.AutomationId,
                        preActionElement.AutomationId,
                        StringComparison.Ordinal)
                    && string.Equals(
                        candidate.Role,
                        preActionElement.Role,
                        StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        candidate.ClassName,
                        preActionElement.ClassName,
                        StringComparison.Ordinal))
                .Take(2)
                .ToArray();
            element = candidates.Length == 1 ? candidates[0] : null;
        }

        if (element is null)
        {
            return new UiActionPostconditionResult(
                Evaluated: true,
                Satisfied: false,
                new[] { "element" },
                "POSTCONDITION_TARGET_UNAVAILABLE",
                "The post-action target was not present in the verification snapshot.");
        }

        var failed = new List<string>();
        if (expected.ExpectedValue is not null
            && !string.Equals(
                expected.ExpectedValue,
                element.Value,
                StringComparison.Ordinal))
        {
            failed.Add("value");
        }

        if (expected.ExpectedToggleState is UiToggleState toggle
            && element.State.ToggleState != toggle)
        {
            failed.Add("toggleState");
        }

        if (expected.ExpectedSelected is bool selected
            && element.State.Selected != selected)
        {
            failed.Add("selected");
        }

        if (expected.ExpectedExpandCollapseState is UiExpandCollapseState expansion
            && element.State.ExpandCollapseState != expansion)
        {
            failed.Add("expandCollapseState");
        }

        if (expected.ExpectedFocused is bool focused
            && element.State.Focused != focused)
        {
            failed.Add("focused");
        }

        if (expected.ExpectedRangeValue is double range)
        {
            if (!double.IsFinite(range)
                || element.State.RangeValue is not double actual
                || !double.IsFinite(actual)
                || Math.Abs(actual - range) > expected.RangeTolerance)
            {
                failed.Add("rangeValue");
            }
        }

        return failed.Count == 0
            ? new UiActionPostconditionResult(
                Evaluated: true,
                Satisfied: true,
                Array.Empty<string>())
            : new UiActionPostconditionResult(
                Evaluated: true,
                Satisfied: false,
                failed.ToArray(),
                "POSTCONDITION_NOT_MET",
                "The verification snapshot did not satisfy every requested postcondition.");
    }
}
