using System.Globalization;
using System.Runtime.InteropServices;
using AgentAccess.Core;
using UIA = Interop.UIAutomationClient;

namespace AgentAccess.Windows;

internal sealed class BackgroundSafeUiaActionClient
{
    internal const string ActionClientName = "CUIAutomation8/IUIAutomation2";
    internal const bool AutoSetFocusDisabled = true;

    private const int ForegroundObservationWindowMilliseconds = 250;
    private const int PostconditionObservationWindowMilliseconds = 500;
    private const int ObservationPollMilliseconds = 10;
    private const int MaxElementCount = 100_000;
    internal const int MaxAncestorDepth = 32;
    private const double NumericTolerance = 0.0001;

    private const int InvokePatternId = 10000;
    private const int ValuePatternId = 10002;
    private const int RangeValuePatternId = 10003;
    private const int ScrollPatternId = 10004;
    private const int ExpandCollapsePatternId = 10005;
    private const int SelectionItemPatternId = 10010;
    private const int TogglePatternId = 10015;
    private const int ScrollItemPatternId = 10017;

    private readonly Func<IntPtr> _foregroundReader;
    private readonly Action? _afterDispatch;

    internal BackgroundSafeUiaActionClient(
        Func<IntPtr>? foregroundReader = null, Action? afterDispatch = null)
    {
        _foregroundReader = foregroundReader ?? DesktopSafetyObservation.ReadForeground;
        _afterDispatch = afterDispatch;
    }

    public UiActionResult Execute(
        UiActionRequest request,
        UiNativeActionBinding registered)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(registered);
        if (!registered.HasStableMutationIdentity)
        {
            return Fail(request, "UNSTABLE_ELEMENT_ID",
                "The snapshot-bound target lacks a stable native identity.");
        }

        var attempt = new MutationAttempt();
        ForegroundMutationMonitor? monitor = null;
        try
        {
            UIA.IUIAutomation automation = new UIA.CUIAutomation8();
            var automation2 = automation as UIA.IUIAutomation2
                ?? throw new BackgroundActionException("UIA2_REQUIRED",
                    "The required background-action interface is unavailable.");
            automation2.AutoSetFocus = 0;
            RequireAutomaticFocusDisabled(automation2);

            var targetHwnd = new IntPtr(registered.NativeWindowHandle);
            ValidateWindowIdentity(registered);
            var root = automation.ElementFromHandle(targetHwnd)
                ?? throw new BackgroundActionException("TARGET_NOT_FOUND",
                    "The snapshot-bound root is unavailable.");
            ValidateRootIdentity(root, registered);
            var element = FindExactElement(
                automation, root, registered.RuntimeId, registered.ProcessId)
                ?? throw new BackgroundActionException("ELEMENT_NOT_FOUND",
                    "The exact snapshot-bound element is unavailable.");

            monitor = new ForegroundMutationMonitor(_foregroundReader);
            attempt.BeforeDispatch = () =>
            {
                monitor.EnsureUnchanged();
                RequireAutomaticFocusDisabled(automation2);
                ValidateWindowIdentity(registered);
                ValidateRootIdentity(automation.ElementFromHandle(targetHwnd), registered);
                if (element.CurrentProcessId != registered.ProcessId
                    || !GetRuntimeId(element).SequenceEqual(registered.RuntimeId))
                {
                    throw new BackgroundActionException("TARGET_IDENTITY_CHANGED",
                        "The snapshot-bound element identity changed.");
                }
                _ = CollectApprovedAncestors(
                    automation, element, registered.RootRuntimeId, registered.ProcessId);
                automation2.AutoSetFocus = 0;
                RequireAutomaticFocusDisabled(automation2);
                monitor.EnsureUnchanged();
            };
            // Validate even a semantic no-op. Every actual dispatch repeats this check.
            attempt.BeforeDispatch();
            OperationResult? operation = null;
            Exception? operationError = null;
            try
            {
                operation = ExecuteCore(
                    automation, root, element, request, registered.ProcessId, monitor, attempt);
                RequireAutomaticFocusDisabled(automation2);
                if (attempt.ProviderMutationDispatched)
                {
                    _afterDispatch?.Invoke();
                }
            }
            catch (Exception ex)
            {
                operationError = ex;
            }

            ObserveForegroundAfterMutation(monitor);
            if (operationError is ForegroundSafetyException)
            {
                throw new ForegroundSafetyException();
            }
            if (operationError is not null)
            {
                if (attempt.ProviderMutationDispatched)
                {
                    return Fail(request, "ACTION_OUTCOME_UNKNOWN",
                        "A mutation was dispatched but not verified. The action authority is revoked; do not retry with a different idempotency key.");
                }
                if (operationError is BackgroundActionException known)
                {
                    return Fail(request, known.Code, known.Message);
                }
                return Fail(request, "PROVIDER_FAILURE",
                    "The isolated provider could not prepare the semantic action.");
            }
            return UiaActionBroker.Success(request, operation!.Message);
        }
        catch (ForegroundSafetyException)
        {
            return Fail(request, "FOREGROUND_CHANGED",
                "Foreground safety failed. The action authority is revoked and any dispatched outcome is uncertain.");
        }
        catch (BackgroundActionException ex)
        {
            return Fail(request, attempt.ProviderMutationDispatched
                    ? "ACTION_OUTCOME_UNKNOWN" : ex.Code,
                attempt.ProviderMutationDispatched
                    ? "A dispatched mutation could not be verified. Do not retry with a different idempotency key."
                    : ex.Message);
        }
        catch (Exception)
        {
            return Fail(request, attempt.ProviderMutationDispatched
                    ? "ACTION_OUTCOME_UNKNOWN" : "PROVIDER_FAILURE",
                "The isolated provider could not safely verify the semantic action.");
        }
        finally
        {
            monitor?.Dispose();
        }
    }

    internal static void RequireAutomaticFocusDisabled(UIA.IUIAutomation2 automation2)
    {
        if (automation2.AutoSetFocus != 0)
        {
            throw new BackgroundActionException("AUTO_FOCUS_DISABLE_FAILED",
                "UI Automation automatic focus could not be disabled.");
        }
    }

    internal static long ReadProcessStartTime(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static void ValidateWindowIdentity(UiNativeActionBinding registered)
    {
        var hwnd = new IntPtr(registered.NativeWindowHandle);
        if (!NativeMethods.IsWindow(hwnd))
        {
            throw new BackgroundActionException("TARGET_NOT_FOUND",
                "The captured target window is no longer live.");
        }
        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId != (uint)registered.ProcessId
            || ReadProcessStartTime(registered.ProcessId) != registered.ProcessStartTimeUtcTicks)
        {
            throw new BackgroundActionException("TARGET_IDENTITY_CHANGED",
                "The captured window or process identity changed.");
        }
    }

    private static void ValidateRootIdentity(
        UIA.IUIAutomationElement root,
        UiNativeActionBinding registered)
    {
        if (root.CurrentProcessId != registered.ProcessId
            || root.CurrentNativeWindowHandle != registered.NativeWindowHandle
            || !GetRuntimeId(root).SequenceEqual(registered.RootRuntimeId))
        {
            throw new BackgroundActionException("TARGET_IDENTITY_CHANGED",
                "The captured root identity changed.");
        }
    }

    private static OperationResult ExecuteCore(
        UIA.IUIAutomation automation,
        UIA.IUIAutomationElement root,
        UIA.IUIAutomationElement element,
        UiActionRequest request,
        int expectedProcessId,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        return request.Action switch
        {
            UiActionKind.Invoke => Invoke(element, foregroundBefore, attempt),
            UiActionKind.SetValue => SetValue(
                element,
                request.Value,
                foregroundBefore,
                attempt),
            UiActionKind.SetRangeValue => SetRangeValue(
                element,
                request.Value,
                foregroundBefore,
                attempt),
            UiActionKind.Toggle => Toggle(
                element,
                request.Value,
                foregroundBefore,
                attempt),
            UiActionKind.Select => Select(element, foregroundBefore, attempt),
            UiActionKind.Expand => ExpandCollapse(
                element,
                expand: true,
                foregroundBefore,
                attempt),
            UiActionKind.Collapse => ExpandCollapse(
                element,
                expand: false,
                foregroundBefore,
                attempt),
            UiActionKind.ScrollForward => Scroll(
                automation,
                root,
                element,
                expectedProcessId,
                forward: true,
                foregroundBefore,
                attempt),
            UiActionKind.ScrollBackward => Scroll(
                automation,
                root,
                element,
                expectedProcessId,
                forward: false,
                foregroundBefore,
                attempt),
            _ => throw new BackgroundActionException(
                "UNSUPPORTED_ACTION",
                "The requested action is not supported by the background-safe mutation client.")
        };
    }

    private static OperationResult Invoke(
        UIA.IUIAutomationElement element,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        var invoke = GetPattern<UIA.IUIAutomationInvokePattern>(
                element,
                InvokePatternId)
            ?? throw new BackgroundActionException(
                "PATTERN_UNAVAILABLE",
                "The target does not expose InvokePattern.");
        attempt.MarkDispatched("Invoke");
        invoke.Invoke();
        EnsureForegroundUnchanged(foregroundBefore);
        return new OperationResult(
            "Invoke",
            "InvokePattern was dispatched without automatic focus; a fresh protected observation must verify the requested target-visible postcondition.");
    }

    private static OperationResult SetValue(
        UIA.IUIAutomationElement element,
        string? requested,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        if (requested is null)
        {
            throw new BackgroundActionException(
                "VALUE_REQUIRED",
                "SetValue requires a value.");
        }

        var value = GetPattern<UIA.IUIAutomationValuePattern>(element, ValuePatternId)
            ?? throw new BackgroundActionException(
                "PATTERN_UNAVAILABLE",
                "The target does not expose ValuePattern.");
        if (value.CurrentIsReadOnly != 0)
        {
            throw new BackgroundActionException(
                "READ_ONLY",
                "The target value is read-only.");
        }

        attempt.MarkDispatched("Value");
        value.SetValue(requested);
        var verified = WaitForPostcondition(
            () => string.Equals(
                value.CurrentValue ?? string.Empty,
                requested,
                StringComparison.Ordinal),
            foregroundBefore);
        if (!verified)
        {
            throw new BackgroundActionException(
                "POSTCONDITION_FAILED",
                "ValuePattern returned without reaching the requested semantic value.");
        }
        return new OperationResult(
            "Value",
            "ValuePattern updated and the requested semantic value was verified without automatic focus.");
    }

    private static OperationResult SetRangeValue(
        UIA.IUIAutomationElement element,
        string? raw,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        if (raw is null
            || !double.TryParse(
                raw,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var requested)
            || !double.IsFinite(requested))
        {
            throw new BackgroundActionException(
                "VALUE_REQUIRED",
                "SetRangeValue requires a finite invariant-culture number.");
        }

        var range = GetPattern<UIA.IUIAutomationRangeValuePattern>(
                element,
                RangeValuePatternId)
            ?? throw new BackgroundActionException(
                "PATTERN_UNAVAILABLE",
                "The target does not expose RangeValuePattern.");
        if (range.CurrentIsReadOnly != 0)
        {
            throw new BackgroundActionException(
                "READ_ONLY",
                "The target range is read-only.");
        }
        if (!double.IsFinite(range.CurrentMinimum)
            || !double.IsFinite(range.CurrentMaximum)
            || range.CurrentMinimum > range.CurrentMaximum)
        {
            throw new BackgroundActionException(
                "INVALID_RANGE",
                "The provider did not report a finite valid range.");
        }
        if (requested < range.CurrentMinimum || requested > range.CurrentMaximum)
        {
            throw new BackgroundActionException(
                "OUT_OF_RANGE",
                "The requested range value is outside the provider-reported bounds.");
        }

        attempt.MarkDispatched("RangeValue");
        range.SetValue(requested);
        var verified = WaitForPostcondition(
            () => Math.Abs(range.CurrentValue - requested) <= NumericTolerance,
            foregroundBefore);
        if (!verified)
        {
            throw new BackgroundActionException(
                "POSTCONDITION_FAILED",
                "RangeValuePattern returned without reaching the requested semantic value.");
        }
        return new OperationResult(
            "RangeValue",
            "RangeValuePattern updated and the requested range value was verified without automatic focus.");
    }

    private static OperationResult Toggle(
        UIA.IUIAutomationElement element,
        string? rawState,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        var target = ParseToggleState(rawState);
        var toggle = GetPattern<UIA.IUIAutomationTogglePattern>(
                element,
                TogglePatternId)
            ?? throw new BackgroundActionException(
                "PATTERN_UNAVAILABLE",
                "The target does not expose TogglePattern.");

        for (var index = 0; index < 3; index++)
        {
            if ((int)toggle.CurrentToggleState == target)
            {
                return new OperationResult(
                    "Toggle",
                    "TogglePattern is in the requested semantic state without automatic focus.");
            }
            attempt.MarkDispatched("Toggle");
            toggle.Toggle();
            EnsureForegroundUnchanged(foregroundBefore);
        }

        var verified = WaitForPostcondition(
            () => (int)toggle.CurrentToggleState == target,
            foregroundBefore);
        if (!verified)
        {
            throw new BackgroundActionException(
                "POSTCONDITION_FAILED",
                "TogglePattern did not reach the requested semantic state.");
        }
        return new OperationResult(
            "Toggle",
            "TogglePattern reached the requested semantic state without automatic focus.");
    }

    private static OperationResult Select(
        UIA.IUIAutomationElement element,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        var selection = GetPattern<UIA.IUIAutomationSelectionItemPattern>(
                element,
                SelectionItemPatternId)
            ?? throw new BackgroundActionException(
                "PATTERN_UNAVAILABLE",
                "The target does not expose SelectionItemPattern.");
        if (selection.CurrentIsSelected == 0)
        {
            attempt.MarkDispatched("SelectionItem");
            selection.Select();
        }
        var verified = WaitForPostcondition(
            () => selection.CurrentIsSelected != 0,
            foregroundBefore);
        if (!verified)
        {
            throw new BackgroundActionException(
                "POSTCONDITION_FAILED",
                "SelectionItemPattern did not reach the selected state.");
        }
        return new OperationResult(
            "SelectionItem",
            "SelectionItemPattern selected the requested element without automatic focus.");
    }

    private static OperationResult ExpandCollapse(
        UIA.IUIAutomationElement element,
        bool expand,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        var pattern = GetPattern<UIA.IUIAutomationExpandCollapsePattern>(
                element,
                ExpandCollapsePatternId)
            ?? throw new BackgroundActionException(
                "PATTERN_UNAVAILABLE",
                "The target does not expose ExpandCollapsePattern.");
        var current = (int)pattern.CurrentExpandCollapseState;
        if (current == 3)
        {
            throw new BackgroundActionException(
                "LEAF_NODE",
                "The target is a leaf node and cannot be expanded or collapsed.");
        }
        var expected = expand ? 1 : 0;
        if (current != expected)
        {
            attempt.MarkDispatched("ExpandCollapse");
            if (expand)
            {
                pattern.Expand();
            }
            else
            {
                pattern.Collapse();
            }
        }
        var verified = WaitForPostcondition(
            () => (int)pattern.CurrentExpandCollapseState == expected,
            foregroundBefore);
        if (!verified)
        {
            throw new BackgroundActionException(
                "POSTCONDITION_FAILED",
                "ExpandCollapsePattern did not reach the requested semantic state.");
        }
        return new OperationResult(
            "ExpandCollapse",
            expand
                ? "The target was expanded and verified without automatic focus."
                : "The target was collapsed and verified without automatic focus.");
    }

    private static OperationResult Scroll(
        UIA.IUIAutomation automation,
        UIA.IUIAutomationElement root,
        UIA.IUIAutomationElement element,
        int expectedProcessId,
        bool forward,
        ForegroundMutationMonitor foregroundBefore,
        MutationAttempt attempt)
    {
        var rootRuntimeId = GetRuntimeId(root);
        if (rootRuntimeId.Length == 0)
        {
            throw new BackgroundActionException(
                "SCROLL_ROOT_ID_UNAVAILABLE",
                "The approved target root has no stable runtime identifier.");
        }

        var ancestors = CollectApprovedAncestors(
            automation, element, rootRuntimeId, expectedProcessId);

        var scrollItem = GetPattern<UIA.IUIAutomationScrollItemPattern>(
            element,
            ScrollItemPatternId);
        if (scrollItem is not null && element.CurrentIsOffscreen != 0)
        {
            attempt.MarkDispatched("ScrollItem");
            scrollItem.ScrollIntoView();
            var verified = WaitForPostcondition(
                () => element.CurrentIsOffscreen == 0,
                foregroundBefore);
            if (!verified)
            {
                throw new BackgroundActionException(
                    "POSTCONDITION_FAILED",
                    "ScrollItemPattern did not bring the element into view.");
            }
            return new OperationResult(
                "ScrollItem",
                "The target was brought into view within the approved root without automatic focus.");
        }

        foreach (var candidate in ancestors)
        {
            if (candidate.CurrentProcessId != expectedProcessId)
            {
                throw new BackgroundActionException(
                    "TARGET_IDENTITY_CHANGED",
                    "A bounded scroll ancestor changed process identity.");
            }
            var scroll = GetPattern<UIA.IUIAutomationScrollPattern>(
                candidate,
                ScrollPatternId);
            if (scroll is null)
            {
                continue;
            }

            var amount = forward
                ? (UIA.ScrollAmount)4
                : (UIA.ScrollAmount)1;
            var none = (UIA.ScrollAmount)2;
            if (scroll.CurrentVerticallyScrollable != 0)
            {
                var before = scroll.CurrentVerticalScrollPercent;
                attempt.MarkDispatched("Scroll");
                scroll.Scroll(none, amount);
                var verified = WaitForPostcondition(
                    () => ScrollChanged(
                        before,
                        scroll.CurrentVerticalScrollPercent,
                        forward),
                    foregroundBefore);
                if (!verified)
                {
                    throw new BackgroundActionException(
                        "POSTCONDITION_FAILED",
                        "ScrollPattern did not produce the requested vertical movement.");
                }
                return new OperationResult(
                    "Scroll",
                    "The target scrolled vertically within the approved root without automatic focus.");
            }
            if (scroll.CurrentHorizontallyScrollable != 0)
            {
                var before = scroll.CurrentHorizontalScrollPercent;
                attempt.MarkDispatched("Scroll");
                scroll.Scroll(amount, none);
                var verified = WaitForPostcondition(
                    () => ScrollChanged(
                        before,
                        scroll.CurrentHorizontalScrollPercent,
                        forward),
                    foregroundBefore);
                if (!verified)
                {
                    throw new BackgroundActionException(
                        "POSTCONDITION_FAILED",
                        "ScrollPattern did not produce the requested horizontal movement.");
                }
                return new OperationResult(
                    "Scroll",
                    "The target scrolled horizontally within the approved root without automatic focus.");
            }
        }

        throw new BackgroundActionException(
            "NOT_SCROLLABLE",
            "No background-safe scroll pattern is available within the approved target root.");
    }

    internal static IReadOnlyList<UIA.IUIAutomationElement> CollectApprovedAncestors(
        UIA.IUIAutomation automation,
        UIA.IUIAutomationElement element,
        IReadOnlyList<int> approvedRootRuntimeId,
        int expectedProcessId)
    {
        var ancestors = new List<UIA.IUIAutomationElement>();
        var current = element;
        for (var depth = 0; depth < MaxAncestorDepth && current is not null; depth++)
        {
            if (current.CurrentProcessId != expectedProcessId)
            {
                throw new BackgroundActionException("TARGET_IDENTITY_CHANGED",
                    "A scroll ancestor escaped the snapshot-bound process.");
            }
            var runtimeId = GetRuntimeId(current);
            if (runtimeId.Length == 0)
            {
                break;
            }
            ancestors.Add(current);
            if (runtimeId.SequenceEqual(approvedRootRuntimeId))
            {
                return ancestors;
            }
            current = automation.ControlViewWalker.GetParentElement(current);
        }
        throw new BackgroundActionException("SCROLL_ANCESTOR_BOUNDARY_UNRESOLVED",
            "The approved root was not reached within bounded ancestry.");
    }

    private static UIA.IUIAutomationElement? FindExactElement(
        UIA.IUIAutomation automation,
        UIA.IUIAutomationElement root,
        IReadOnlyList<int> expectedRuntimeId,
        int expectedProcessId)
    {
        var condition = automation.CreateTrueCondition();
        var elements = root.FindAll((UIA.TreeScope)7, condition);
        if (elements.Length > MaxElementCount)
        {
            throw new BackgroundActionException(
                "ELEMENT_LIMIT_EXCEEDED",
                "The target accessibility tree exceeded the bounded element limit.");
        }

        var expected = expectedRuntimeId.ToArray();
        for (var index = 0; index < elements.Length; index++)
        {
            var candidate = elements.GetElement(index);
            if (candidate.CurrentProcessId != expectedProcessId)
            {
                continue;
            }
            int[] runtimeId;
            try
            {
                runtimeId = candidate.GetRuntimeId();
            }
            catch (COMException)
            {
                continue;
            }
            if (runtimeId.AsSpan().SequenceEqual(expected))
            {
                return candidate;
            }
        }
        return null;
    }

    private static T? GetPattern<T>(
        UIA.IUIAutomationElement element,
        int patternId)
        where T : class
    {
        try
        {
            return element.GetCurrentPattern(patternId) as T;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static int[] GetRuntimeId(UIA.IUIAutomationElement element)
    {
        try
        {
            return element.GetRuntimeId();
        }
        catch (COMException)
        {
            return Array.Empty<int>();
        }
    }

    private static int ParseToggleState(string? raw) =>
        raw?.Trim().ToLowerInvariant() switch
        {
            "off" => 0,
            "on" => 1,
            "indeterminate" => 2,
            _ => throw new BackgroundActionException(
                "INVALID_TOGGLE_STATE",
                "Toggle requires a target value of on, off, or indeterminate.")
        };

    private static bool ScrollChanged(
        double before,
        double after,
        bool forward)
    {
        if (before < 0 || after < 0)
        {
            return false;
        }
        return forward
            ? after > before + NumericTolerance
            : after < before - NumericTolerance;
    }

    private static bool WaitForPostcondition(
        Func<bool> predicate,
        ForegroundMutationMonitor foregroundBefore)
    {
        var deadline = Environment.TickCount64
            + PostconditionObservationWindowMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            EnsureForegroundUnchanged(foregroundBefore);
            if (predicate())
            {
                EnsureForegroundUnchanged(foregroundBefore);
                return true;
            }
            Thread.Sleep(ObservationPollMilliseconds);
        }
        EnsureForegroundUnchanged(foregroundBefore);
        var result = predicate();
        EnsureForegroundUnchanged(foregroundBefore);
        return result;
    }

    private static void EnsureForegroundUnchanged(ForegroundMutationMonitor monitor) =>
        monitor.EnsureUnchanged();

    private static void ObserveForegroundAfterMutation(ForegroundMutationMonitor monitor)
    {
        var deadline = Environment.TickCount64 + ForegroundObservationWindowMilliseconds;
        do
        {
            monitor.EnsureUnchanged();
            Thread.Sleep(ObservationPollMilliseconds);
        } while (Environment.TickCount64 < deadline);
        monitor.EnsureUnchanged();
    }

    private static UiActionResult Fail(
        UiActionRequest request,
        string code,
        string message) =>
        UiaActionBroker.Fail(request, code, message);

    private sealed record OperationResult(string Pattern, string Message);

    private sealed class MutationAttempt
    {
        public Action? BeforeDispatch { get; set; }
        public bool ProviderMutationDispatched { get; private set; }
        public string? Pattern { get; private set; }

        public void MarkDispatched(string pattern)
        {
            BeforeDispatch?.Invoke();
            ProviderMutationDispatched = true;
            Pattern = pattern;
        }
    }

    internal sealed class BackgroundActionException : Exception
    {
        public BackgroundActionException(string code, string message)
            : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(
            IntPtr window,
            out uint processId);

    }
}
