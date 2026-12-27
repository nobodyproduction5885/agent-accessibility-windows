using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Provider.Supervisor;

internal static partial class BackgroundActionAcceptance
{
    internal static Task ValueAsync(string worker) =>
        MutateAsync(worker, "Value", "ProjectName", UiActionKind.SetValue,
            "background-safe-synthetic-value",
            (before, after) => Find(after, "ProjectName").Value == "background-safe-synthetic-value"
                && Find(before, "ProjectName").Value != Find(after, "ProjectName").Value);

    internal static Task RangeAsync(string worker) =>
        MutateAsync(worker, "RangeValue", "Confidence", UiActionKind.SetRangeValue, "70",
            (before, after) => Find(after, "Confidence").State.RangeValue is double value
                && Math.Abs(value - 70) < 0.0001
                && Find(before, "Confidence").State.RangeValue != value);

    internal static Task InvokeAsync(string worker) =>
        MutateAsync(worker, "Invoke", "RunAction", UiActionKind.Invoke, null,
            (before, after) =>
            {
                var progress = Find(before, "Progress");
                var expected = new UiActionPostcondition(
                    ExpectedRangeValue: progress.State.RangeValue!.Value + 25);
                return UiActionPostconditionEvaluator.Evaluate(expected, after, progress).Satisfied;
            });

    internal static async Task FamiliesAsync(string worker)
    {
        await MutateAsync(worker, "Toggle", "EnableAgents", UiActionKind.Toggle, "off",
            (before, after) => Find(before, "EnableAgents").State.ToggleState == UiToggleState.On
                && Find(after, "EnableAgents").State.ToggleState == UiToggleState.Off);
        await MutateAsync(worker, "SelectionItem", "PriorityHigh", UiActionKind.Select, null,
            (before, after) => Find(before, "PriorityHigh").State.Selected == false
                && Find(after, "PriorityHigh").State.Selected == true);
        await MutateAsync(worker, "Expand", "AdvancedOptions", UiActionKind.Expand, null,
            (before, after) => Find(before, "AdvancedOptions").State.ExpandCollapseState
                    == UiExpandCollapseState.Collapsed
                && Find(after, "AdvancedOptions").State.ExpandCollapseState
                    == UiExpandCollapseState.Expanded);
        await MutateAsync(worker, "Collapse", "AdvancedOptions", UiActionKind.Collapse, null,
            (before, after) => Find(before, "AdvancedOptions").State.ExpandCollapseState
                    == UiExpandCollapseState.Expanded
                && Find(after, "AdvancedOptions").State.ExpandCollapseState
                    == UiExpandCollapseState.Collapsed);
        await MutateAsync(worker, "ScrollForward", "ContentScroller", UiActionKind.ScrollForward, null,
            (before, after) => Find(after, "ContentScroller").State.VerticalScrollPercent
                > Find(before, "ContentScroller").State.VerticalScrollPercent);
        await MutateAsync(worker, "ScrollBackward", "ContentScroller", UiActionKind.ScrollBackward, null,
            (before, after) => Find(after, "ContentScroller").State.VerticalScrollPercent
                < Find(before, "ContentScroller").State.VerticalScrollPercent);
        await MutateAsync(worker, "ScrollItem", "PriorityScrollItem", UiActionKind.ScrollForward, null,
            (before, after) => Find(before, "PriorityScrollItem").State.Offscreen
                && !Find(after, "PriorityScrollItem").State.Offscreen
                && Find(after, "Priority").State.VerticalScrollPercent
                    > Find(before, "Priority").State.VerticalScrollPercent);
    }

    private static async Task MutateAsync(string worker, string family,
        string automationId, UiActionKind action, string? value,
        Func<UiSnapshot, UiSnapshot, bool> verify)
    {
        var fixture = await GetFixtureAsync();
        var beforeDesktop = fixture.Before();
        await using var supervisor = new ProviderSupervisor(NativeOptions(worker));
        var before = await supervisor.CaptureWindowAsync(fixture.Handle);
        Require(before.Window.ProcessId == fixture.Target.Id, "Captured process identity mismatch.");
        var target = Find(before, automationId);
        Require(target.SupportedActions.Contains(action), $"Native {family} capability unavailable; offscreen={target.State.Offscreen}.");
        var request = new UiActionRequest(before.Id, target.Id, action, value, Confirmed: true);
        _ = fixture.Before();
        var result = await supervisor.ExecuteAsync(request);
        var observedForeground = AgentAccess.Windows.DesktopSafetyObservation.ReadForeground();
        Require(result.Succeeded, $"Native {family} failed with {result.ErrorCode}; targetForeground={observedForeground == fixture.Target.MainWindowHandle}; witnessForeground={observedForeground == fixture.Witness.MainWindowHandle}.");
        Require(supervisor.CurrentSnapshotId is null, "The pre-action registry survived dispatch.");
        var after = await supervisor.CaptureObservationWindowAsync(fixture.Handle);
        Require(before.Id != after.Id, "Verification reused the pre-action snapshot.");
        Require(after.Window.ProcessId == fixture.Target.Id
            && after.Window.NativeWindowHandle == fixture.Handle, "Verification target drifted.");
        Require(supervisor.CurrentSnapshotId is null, "Observation published mutation authority.");
        Require(verify(before, after), $"Native {family} semantic postcondition failed.");
        var stale = await supervisor.ExecuteAsync(request);
        Require(!stale.Succeeded && stale.ErrorCode == "PROVIDER_GENERATION_STALE",
            "Later stale mutation was accepted.");
        if (family == "Value")
        {
            // Read-only observation above must not contaminate later native authority.
            var recaptured = await supervisor.CaptureWindowAsync(fixture.Handle);
            var exact = Find(recaptured, automationId);
            var followup = new UiActionRequest(recaptured.Id, exact.Id, action,
                "background-safe-after-observation", Confirmed: true);
            var secondBefore = fixture.Before();
            var second = await supervisor.ExecuteAsync(followup);
            Require(second.Succeeded, $"Value after observation failed: {second.ErrorCode}.");
            var observed = await supervisor.CaptureObservationWindowAsync(fixture.Handle);
            Require(Find(observed, automationId).Value == "background-safe-after-observation",
                "Value after observation postcondition failed.");
            fixture.Verify(secondBefore, "ValueAfterReadOnlyObservation");
        }
        fixture.Verify(beforeDesktop, family);
        Interlocked.Increment(ref _verifiedFamilies);
    }
}
