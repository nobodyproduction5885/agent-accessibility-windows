using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Policy;
using AgentAccess.State;

var tests = new List<(string Name, Action Run)>
{
    ("Fingerprint IDs are deterministic and namespaced", FingerprintIdsAreDeterministic),
    ("Window selectors are deterministic", WindowSelectorsAreDeterministic),
    ("Shared JSON uses camel-case enums", SharedJsonUsesCamelCaseEnums),
    ("Action JSON rejects missing required fields", ActionJsonRejectsMissingFields),
    ("Action JSON rejects numeric enums", ActionJsonRejectsNumericEnums),
    ("Action JSON rejects unknown members", ActionJsonRejectsUnknownMembers),
    ("Snapshot diff identifies semantic changes", SnapshotDiffIdentifiesSemanticChanges),
    ("Snapshot diff identifies a window change", SnapshotDiffIdentifiesWindowChange),
    ("State store retains bounded history", StateStoreRetainsBoundedHistory),
    ("State store resolves snapshots by ID", StateStoreResolvesSnapshots),
    ("Actions are disabled by default", ActionsDisabledByDefault),
    ("Unsupported action schemas are denied", UnsupportedActionSchemasAreDenied),
    ("Missing live registries are denied", MissingLiveRegistriesAreDenied),
    ("Stale registry snapshots are denied", StaleRegistrySnapshotsAreDenied),
    ("Unsupported element actions are denied", UnsupportedElementActionsAreDenied),
    ("Mutation requires confirmation", MutationRequiresConfirmation),
    ("Sensitive action requires confirmation", SensitiveActionRequiresConfirmation),
    ("Reversible focus is not escalated by sensitive labels", SensitiveLabelsDoNotEscalateFocus),
    ("Password actions are sensitive", PasswordActionsAreSensitive),
    ("Toggle requires a deterministic target", ToggleRequiresDeterministicTarget),
    ("Toggle aliases are denied", ToggleAliasesAreDenied),
    ("Range values are bounds checked", RangeValuesAreBoundsChecked),
    ("Confirmed in-range values are allowed", ConfirmedRangeValuesAreAllowed),
    ("Read-only values are denied", ReadOnlyValuesAreDenied),
    ("Disabled elements are denied", DisabledElementsAreDenied)
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS  {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}: {ex.Message}");
    }
}

Console.WriteLine();
Console.WriteLine($"{tests.Count - failures}/{tests.Count} self-tests passed.");
Environment.ExitCode = failures == 0 ? 0 : 1;

static void FingerprintIdsAreDeterministic()
{
    var first = FingerprintIdFactory.CreateElementId("root|0|button|Save");
    var second = FingerprintIdFactory.CreateElementId("root|0|button|Save");
    var different = FingerprintIdFactory.CreateElementId("root|0|button|Cancel");

    Assert(first == second, "same fingerprint produced different IDs");
    Assert(first != different, "different fingerprints produced the same ID");
    Assert(first.StartsWith("ui_", StringComparison.Ordinal), "element ID prefix missing");
    Assert(first.Length == 27, "element ID should contain a 24-character hash suffix");
}

static void WindowSelectorsAreDeterministic()
{
    UiWindowCandidate[] windows =
    [
        new(30, 3, "sample", "Sample Settings", 2),
        new(20, 2, "sample", "Sample Editor", 1),
        new(10, 1, "other", "Other", 0)
    ];

    var matches = UiWindowSelector.Match(windows, title: "sample", processName: "sample");
    Assert(matches.Select(window => window.NativeWindowHandle).SequenceEqual([20L, 30L]),
        "matches were not returned in z-order");
    Assert(UiWindowSelector.Match(windows, nativeWindowHandle: 10).Single().Title == "Other",
        "exact handle selector failed");
}

static void SharedJsonUsesCamelCaseEnums()
{
    var request = new UiActionRequest("snap_1", "ui_1", UiActionKind.Invoke, Confirmed: true);
    var json = JsonSerializer.Serialize(request, AgentAccessJson.CreateOptions());
    Assert(json.Contains("\"action\":\"invoke\"", StringComparison.Ordinal),
        "enum was not serialized as camel-case text");

    var roundTrip = JsonSerializer.Deserialize<UiActionRequest>(json, AgentAccessJson.CreateOptions());
    Assert(roundTrip == request, "action request did not round-trip through shared JSON options");
}

static void ActionJsonRejectsMissingFields()
{
    const string missingSchema =
        "{\"snapshotId\":\"snap_1\",\"elementId\":\"ui_1\",\"action\":\"focus\",\"confirmed\":false}";

    try
    {
        _ = JsonSerializer.Deserialize<UiActionRequest>(
            missingSchema,
            AgentAccessJson.CreateOptions());
        throw new InvalidOperationException("missing schemaVersion was accepted");
    }
    catch (JsonException)
    {
        // Expected: JsonRequired enforces the versioned wire contract.
    }
}

static void ActionJsonRejectsNumericEnums()
{
    const string numericAction =
        "{\"schemaVersion\":\"1.0\",\"snapshotId\":\"snap_1\",\"elementId\":\"ui_1\",\"action\":1,\"confirmed\":false}";

    try
    {
        _ = JsonSerializer.Deserialize<UiActionRequest>(
            numericAction,
            AgentAccessJson.CreateOptions());
        throw new InvalidOperationException("numeric action enum was accepted");
    }
    catch (JsonException)
    {
        // Expected: the wire contract permits named enum values only.
    }
}

static void ActionJsonRejectsUnknownMembers()
{
    const string unknownMember =
        "{\"schemaVersion\":\"1.0\",\"snapshotId\":\"snap_1\",\"elementId\":\"ui_1\",\"action\":\"focus\",\"confirmed\":false,\"unexpected\":true}";

    try
    {
        _ = JsonSerializer.Deserialize<UiActionRequest>(
            unknownMember,
            AgentAccessJson.CreateOptions());
        throw new InvalidOperationException("unknown action member was accepted");
    }
    catch (JsonException)
    {
        // Expected: additional action members are rejected.
    }
}

static void SnapshotDiffIdentifiesSemanticChanges()
{
    var differ = new SnapshotDiffer();
    var before = Snapshot(
        "snap_before",
        Element("ui_a", "button", "Save", null, focused: true));
    var after = Snapshot(
        "snap_after",
        Element("ui_a", "button", "Save", "done", focused: false),
        Element("ui_b", "text", "Complete", null, focused: true));

    var diff = differ.Diff(before, after);
    Assert(diff.AddedElementIds.SequenceEqual(["ui_b"]), "added element not detected");
    Assert(diff.ChangedElements.Any(change =>
            change.ElementId == "ui_a" && change.Fields.Contains("value")),
        "value change not detected");
    Assert(diff.CurrentFocusedElementId == "ui_b", "focus change not detected");
    Assert(diff.HasChanges, "changed snapshots reported no changes");
}

static void SnapshotDiffIdentifiesWindowChange()
{
    var differ = new SnapshotDiffer();
    var before = Snapshot("snap_before", Element("ui_a", "window", "One", null, false));
    var after = SnapshotForWindow(
        "snap_after",
        22,
        Element("ui_b", "window", "Two", null, false));

    var diff = differ.Diff(before, after);
    Assert(diff.WindowChanged, "window transition not detected");
}

static void StateStoreRetainsBoundedHistory()
{
    var store = new InMemoryUiStateStore(new SnapshotDiffer(), capacity: 2);
    store.Add(Snapshot("snap_1", Element("ui_a", "button", "A", null, false)));
    store.Add(Snapshot("snap_2", Element("ui_a", "button", "A", null, true)));
    store.Add(Snapshot("snap_3", Element("ui_a", "button", "A", "changed", true)));

    Assert(store.Latest?.Id == "snap_3", "latest snapshot incorrect");
    Assert(store.Recent.Count == 2, "history capacity was not enforced");
    Assert(store.Get("snap_1") is null, "evicted snapshot remained addressable");
}

static void StateStoreResolvesSnapshots()
{
    var store = new InMemoryUiStateStore(new SnapshotDiffer());
    var snapshot = Snapshot("snap_lookup", Element("ui_a", "button", "A", null, false));
    store.Add(snapshot);
    Assert(ReferenceEquals(store.Get("snap_lookup"), snapshot), "snapshot lookup failed");
    Assert(store.Get(string.Empty) is null, "blank snapshot ID should not resolve");
}

static void ActionsDisabledByDefault()
{
    var policy = new DefaultUiActionPolicy();
    var snapshot = Snapshot("snap_1", Element("ui_a", "button", "A", null, false));
    var request = new UiActionRequest(snapshot.Id, "ui_a", UiActionKind.Focus);
    var result = policy.Evaluate(Context(false, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny, "disabled actions were not denied");
}

static void UnsupportedActionSchemasAreDenied()
{
    var policy = new DefaultUiActionPolicy();
    var snapshot = Snapshot("snap_1", Element("ui_a", "button", "A", null, false));
    var request = new UiActionRequest(
        snapshot.Id,
        "ui_a",
        UiActionKind.Focus,
        SchemaVersion: "999.0");

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny,
        "unsupported action schema was not denied");
}

static void MissingLiveRegistriesAreDenied()
{
    var policy = new DefaultUiActionPolicy();
    var snapshot = Snapshot("snap_1", Element("ui_a", "button", "A", null, false));
    var request = new UiActionRequest(snapshot.Id, "ui_a", UiActionKind.Focus);
    var context = Context(true, request, snapshot) with
    {
        ActiveRegistrySnapshotId = null
    };

    var result = policy.Evaluate(context);
    Assert(result.Decision == UiPolicyDecisionKind.Deny,
        "an action was allowed without a live UIA registry");
}

static void StaleRegistrySnapshotsAreDenied()
{
    var policy = new DefaultUiActionPolicy();
    var snapshot = Snapshot("snap_old", Element("ui_a", "button", "A", null, false));
    var request = new UiActionRequest(snapshot.Id, "ui_a", UiActionKind.Focus);
    var context = Context(true, request, snapshot) with
    {
        ActiveRegistrySnapshotId = "snap_new"
    };

    var result = policy.Evaluate(context);
    Assert(result.Decision == UiPolicyDecisionKind.Deny, "stale snapshot was not denied");
}

static void UnsupportedElementActionsAreDenied()
{
    var policy = new DefaultUiActionPolicy();
    var element = Element(
        "ui_a",
        "text",
        "Status",
        null,
        false,
        supportedActions: [UiActionKind.Focus]);
    var snapshot = Snapshot("snap_1", element);
    var request = new UiActionRequest(snapshot.Id, element.Id, UiActionKind.Invoke, Confirmed: true);
    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny, "unsupported action was not denied");
}

static void MutationRequiresConfirmation()
{
    var policy = new DefaultUiActionPolicy();
    var snapshot = Snapshot("snap_1", Element("ui_a", "button", "Save", null, false));
    var request = new UiActionRequest(snapshot.Id, "ui_a", UiActionKind.Invoke);
    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.RequireConfirmation,
        "Invoke did not require confirmation");
}

static void SensitiveActionRequiresConfirmation()
{
    var policy = new DefaultUiActionPolicy();
    var target = Element("ui_a", "button", "Delete project", null, false);
    var snapshot = Snapshot("snap_1", target);
    var previewRequest = new UiActionRequest(snapshot.Id, target.Id, UiActionKind.Invoke);
    var confirmedRequest = previewRequest with { Confirmed = true };

    var preview = policy.Evaluate(Context(true, previewRequest, snapshot));
    var confirmed = policy.Evaluate(Context(true, confirmedRequest, snapshot));
    Assert(preview.Risk == UiActionRisk.Sensitive
        && preview.Decision == UiPolicyDecisionKind.RequireConfirmation,
        "sensitive action was not held");
    Assert(confirmed.Decision == UiPolicyDecisionKind.Allow,
        "confirmed sensitive action was not allowed");
}

static void SensitiveLabelsDoNotEscalateFocus()
{
    var policy = new DefaultUiActionPolicy();
    var target = Element(
        "ui_delete",
        "button",
        "Delete project",
        null,
        false,
        supportedActions: [UiActionKind.Focus, UiActionKind.Invoke]);
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(snapshot.Id, target.Id, UiActionKind.Focus);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Allow
        && result.Risk == UiActionRisk.Reversible,
        "a reversible focus action was incorrectly escalated");
}

static void PasswordActionsAreSensitive()
{
    var policy = new DefaultUiActionPolicy();
    var target = Element(
        "ui_password",
        "textbox",
        "Password",
        null,
        false,
        password: true,
        supportedActions: [UiActionKind.Focus, UiActionKind.SetValue]);
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(
        snapshot.Id,
        target.Id,
        UiActionKind.SetValue,
        Value: "synthetic",
        Confirmed: false);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Risk == UiActionRisk.Sensitive
        && result.Decision == UiPolicyDecisionKind.RequireConfirmation,
        "password write was not treated as sensitive");
}

static void ToggleRequiresDeterministicTarget()
{
    var policy = new DefaultUiActionPolicy();
    var target = Element(
        "ui_toggle",
        "checkbox",
        "Enable feature",
        null,
        false,
        supportedActions: [UiActionKind.Focus, UiActionKind.Toggle]);
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(
        snapshot.Id,
        target.Id,
        UiActionKind.Toggle,
        Confirmed: true);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny,
        "non-deterministic toggle request was not denied");
}

static void ToggleAliasesAreDenied()
{
    var policy = new DefaultUiActionPolicy();
    var target = Element(
        "ui_toggle",
        "checkbox",
        "Enable feature",
        null,
        false,
        supportedActions: [UiActionKind.Focus, UiActionKind.Toggle]);
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(
        snapshot.Id,
        target.Id,
        UiActionKind.Toggle,
        Value: "true",
        Confirmed: true);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny,
        "toggle alias outside the versioned contract was accepted");
}

static void RangeValuesAreBoundsChecked()
{
    var policy = new DefaultUiActionPolicy();
    var target = RangeElement(readOnly: false);
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(
        snapshot.Id,
        target.Id,
        UiActionKind.SetRangeValue,
        Value: "101",
        Confirmed: true);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny,
        "out-of-range value was not denied");
}

static void ConfirmedRangeValuesAreAllowed()
{
    var policy = new DefaultUiActionPolicy();
    var target = RangeElement(readOnly: false);
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(
        snapshot.Id,
        target.Id,
        UiActionKind.SetRangeValue,
        Value: "75.5",
        Confirmed: true);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Allow,
        "confirmed in-range value was not allowed");
}

static void ReadOnlyValuesAreDenied()
{
    var policy = new DefaultUiActionPolicy();
    var target = Element(
        "ui_value",
        "textbox",
        "Read only",
        "fixed",
        false,
        readOnly: true,
        supportedActions: [UiActionKind.Focus, UiActionKind.SetValue]);
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(
        snapshot.Id,
        target.Id,
        UiActionKind.SetValue,
        Value: "changed",
        Confirmed: true);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny, "read-only value was not denied");
}

static void DisabledElementsAreDenied()
{
    var policy = new DefaultUiActionPolicy();
    var target = Element(
        "ui_disabled",
        "button",
        "Disabled",
        null,
        false,
        supportedActions: [UiActionKind.Focus, UiActionKind.Invoke],
        stateOverride: new UiElementState(
            Enabled: false,
            Offscreen: false,
            Focused: false,
            KeyboardFocusable: true,
            Password: false,
            ReadOnly: false));
    var snapshot = Snapshot("snap_1", target);
    var request = new UiActionRequest(
        snapshot.Id,
        target.Id,
        UiActionKind.Invoke,
        Confirmed: true);

    var result = policy.Evaluate(Context(true, request, snapshot));
    Assert(result.Decision == UiPolicyDecisionKind.Deny,
        "a disabled element action was not denied");
}

static UiActionContext Context(
    bool enabled,
    UiActionRequest request,
    UiSnapshot snapshot) =>
    new(
        enabled,
        request,
        snapshot,
        snapshot.Find(request.ElementId),
        snapshot.Id);

static UiSnapshot Snapshot(string id, params UiElement[] elements) =>
    SnapshotForWindow(id, 11, elements);

static UiSnapshot SnapshotForWindow(string id, long nativeWindowHandle, params UiElement[] elements)
{
    var focused = elements.FirstOrDefault(element => element.State.Focused)?.Id;
    return new UiSnapshot(
        id,
        DateTimeOffset.UtcNow,
        new UiWindow(elements[0].Id, "Test", 1, "test", nativeWindowHandle),
        focused,
        elements,
        false,
        10,
        100);
}

static UiElement RangeElement(bool readOnly) =>
    Element(
        "ui_range",
        "slider",
        "Confidence",
        "50",
        false,
        readOnly: readOnly,
        supportedActions: [UiActionKind.Focus, UiActionKind.SetRangeValue],
        stateOverride: new UiElementState(
            Enabled: true,
            Offscreen: false,
            Focused: false,
            KeyboardFocusable: true,
            Password: false,
            ReadOnly: readOnly,
            RangeValue: 50,
            RangeMinimum: 0,
            RangeMaximum: 100));

static UiElement Element(
    string id,
    string role,
    string name,
    string? value,
    bool focused,
    bool password = false,
    bool readOnly = false,
    IReadOnlyList<UiActionKind>? supportedActions = null,
    UiElementState? stateOverride = null)
{
    var state = stateOverride ?? new UiElementState(
        Enabled: true,
        Offscreen: false,
        Focused: focused,
        KeyboardFocusable: true,
        Password: password,
        ReadOnly: readOnly);
    return new UiElement(
        id,
        null,
        role,
        name,
        value,
        id,
        "TestClass",
        "Test",
        role,
        new UiBounds(0, 0, 100, 30),
        state,
        ["InvokePatternIdentifiers.Pattern"],
        supportedActions ?? [UiActionKind.Focus, UiActionKind.Invoke],
        [],
        0,
        1,
        11,
        [1, id.GetHashCode(StringComparison.Ordinal)],
        id);
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
