using AgentAccess.Core;
using AgentAccess.DeveloperView;

var tests = new (string Name, Action Run)[]
{
    ("unnamed interactive diagnostic", UnnamedInteractive),
    ("duplicate automation diagnostic", DuplicateAutomation),
    ("password leak diagnostic", PasswordLeak),
    ("range diagnostic", InvalidRange),
    ("orphan diagnostic", Orphan),
    ("focus ambiguity diagnostic", FocusAmbiguity),
    ("truncation diagnostic", Truncation),
    ("custom surface diagnostic", CustomSurface),
    ("tree search retains ancestor", TreeSearch),
    ("tree role filter", TreeRole),
    ("tree changed filter", TreeChanged),
    ("tree bounded", TreeBounded),
    ("comparison add remove", ComparisonAddRemove),
    ("comparison state fields", ComparisonFields),
    ("comparison generation", ComparisonGeneration),
    ("export default redacts text", ExportRedacts),
    ("export opt in includes nonpassword", ExportOptIn),
    ("export never includes password", ExportPassword),
    ("export field manifest", ExportManifest),
    ("tree cycle safe", TreeCycle)
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures.Add($"{test.Name}: {ex.Message}");
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

Console.WriteLine($"Developer View self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
if (failures.Count != 0)
{
    Environment.ExitCode = 1;
}

static void UnnamedInteractive() => HasDiagnostic(
    Snapshot(Element("root", null, "window", children: ["button"]),
        Element("button", "root", "button", actions: [UiActionKind.Invoke])),
    "INTERACTIVE_NAME_MISSING");

static void DuplicateAutomation() => HasDiagnostic(
    Snapshot(Element("root", null, "window", children: ["a", "b"]),
        Element("a", "root", "button", name: "A", automationId: "same"),
        Element("b", "root", "button", name: "B", automationId: "same")),
    "AUTOMATION_ID_DUPLICATE");

static void PasswordLeak() => HasDiagnostic(
    Snapshot(Element("root", null, "window"),
        Element("password", "root", "edit", value: "secret", password: true)),
    "PASSWORD_VALUE_PRESENT");

static void InvalidRange() => HasDiagnostic(
    Snapshot(Element("root", null, "window"),
        Element("range", "root", "slider", range: 15, minimum: 0, maximum: 10)),
    "RANGE_STATE_INVALID");

static void Orphan() => HasDiagnostic(
    Snapshot(Element("root", null, "window"),
        Element("orphan", "missing", "button")),
    "PARENT_REFERENCE_MISSING");

static void FocusAmbiguity() => HasDiagnostic(
    Snapshot(Element("root", null, "window", focused: true),
        Element("other", "root", "button", focused: true)),
    "FOCUS_AMBIGUOUS");

static void Truncation() => HasDiagnostic(
    SnapshotWithTruncation(true, Element("root", null, "window")),
    "CAPTURE_TRUNCATED");

static void CustomSurface() => HasDiagnostic(
    Snapshot(Element("root", null, "window"),
        Element("custom", "root", "custom")),
    "CUSTOM_SURFACE_EMPTY");

static void TreeSearch()
{
    var snapshot = Snapshot(
        Element("root", null, "window", children: ["panel"]),
        Element("panel", "root", "pane", children: ["button"]),
        Element("button", "panel", "button", name: "Needle"));
    var result = AgentViewTreeBuilder.Build(
        snapshot,
        [],
        new AgentViewFilter(SearchText: "needle"));
    Equal(3, result.VisibleElements);
    Equal("root", result.Roots.Single().ElementId);
}

static void TreeRole()
{
    var snapshot = Snapshot(
        Element("root", null, "window", children: ["button", "edit"]),
        Element("button", "root", "button"),
        Element("edit", "root", "edit"));
    var result = AgentViewTreeBuilder.Build(
        snapshot,
        [],
        new AgentViewFilter(Role: "button"));
    Equal(2, result.VisibleElements);
    Equal(1, result.MatchedElements);
}

static void TreeChanged()
{
    var snapshot = Snapshot(
        Element("root", null, "window", children: ["button"]),
        Element("button", "root", "button"));
    var result = AgentViewTreeBuilder.Build(
        snapshot,
        [],
        new AgentViewFilter(ChangedOnly: true),
        new HashSet<string>(["button"], StringComparer.Ordinal));
    Equal(2, result.VisibleElements);
}

static void TreeBounded()
{
    var elements = new List<UiElement>
    {
        Element("root", null, "window",
            children: Enumerable.Range(0, 20)
                .Select(index => "c" + index)
                .ToArray())
    };
    elements.AddRange(Enumerable.Range(0, 20)
        .Select(index => Element("c" + index, "root", "button")));
    var result = AgentViewTreeBuilder.Build(
        Snapshot(elements.ToArray()),
        [],
        new AgentViewFilter(MaxNodes: 5));
    Equal(5, result.VisibleElements);
    True(result.Truncated);
}

static void ComparisonAddRemove()
{
    var left = Snapshot(Element("root", null, "window"),
        Element("old", "root", "button"));
    var right = Snapshot(Element("root", null, "window"),
        Element("new", "root", "button"));
    var result = AgentViewSnapshotComparer.Compare(left, right);
    Equal(1, result.Added);
    Equal(1, result.Removed);
}

static void ComparisonFields()
{
    var left = Snapshot(Element("root", null, "window"),
        Element("item", "root", "button", name: "Before"));
    var right = Snapshot(Element("root", null, "window"),
        Element("item", "root", "button", name: "After", enabled: false));
    var result = AgentViewSnapshotComparer.Compare(left, right);
    var fields = result.Changes.Single(change => change.ElementId == "item").Fields;
    True(fields.Contains("name"));
    True(fields.Contains("state"));
}

static void ComparisonGeneration()
{
    var left = Snapshot(Element("root", null, "window"));
    var right = Snapshot(Element("root", null, "window"));
    var result = AgentViewSnapshotComparer.Compare(
        left,
        right,
        Metadata(left, 1),
        Metadata(right, 2));
    True(result.WorkerGenerationChanged);
}

static void ExportRedacts()
{
    var snapshot = Snapshot(Element("root", null, "window", name: "Window Secret", value: "Value Secret"));
    var json = AgentViewDiagnosticExporter.Serialize(
        AgentViewDiagnosticExporter.CreateBundle(snapshot, []));
    False(json.Contains("Window Secret", StringComparison.Ordinal));
    False(json.Contains("Value Secret", StringComparison.Ordinal));
    False(json.Contains(snapshot.Window.Title, StringComparison.Ordinal));
}

static void ExportOptIn()
{
    var snapshot = Snapshot(Element("root", null, "window", name: "Allowed Name", value: "Allowed Value"));
    var json = AgentViewDiagnosticExporter.Serialize(
        AgentViewDiagnosticExporter.CreateBundle(
            snapshot,
            [],
            options: new AgentViewExportOptions(true, true)));
    True(json.Contains("Allowed Name", StringComparison.Ordinal));
    True(json.Contains("Allowed Value", StringComparison.Ordinal));
}

static void ExportPassword()
{
    var snapshot = Snapshot(Element("root", null, "window"),
        Element("password", "root", "edit", name: "Password", value: "Never Export", password: true));
    var json = AgentViewDiagnosticExporter.Serialize(
        AgentViewDiagnosticExporter.CreateBundle(
            snapshot,
            [],
            options: new AgentViewExportOptions(true, true)));
    False(json.Contains("Never Export", StringComparison.Ordinal));
}

static void ExportManifest()
{
    var bundle = AgentViewDiagnosticExporter.CreateBundle(
        Snapshot(Element("root", null, "window")),
        []);
    True(bundle.ExcludedFields.Contains("elementNames"));
    True(bundle.ExcludedFields.Contains("passwordValues"));
}

static void TreeCycle()
{
    var snapshot = Snapshot(
        Element("a", "b", "pane", children: ["b"]),
        Element("b", "a", "pane", children: ["a"]));
    var result = AgentViewTreeBuilder.Build(snapshot, []);
    True(result.VisibleElements <= 2);
}

static void HasDiagnostic(UiSnapshot snapshot, string code)
{
    var diagnostics = AgentViewDiagnostics.Analyze(snapshot);
    True(diagnostics.Any(item => item.Code == code));
}

static ProviderSnapshotMetadata Metadata(UiSnapshot snapshot, long generation) =>
    new(snapshot.Id, generation, null, false, snapshot.Elements.Count, snapshot.Truncated, 1, null, snapshot.CapturedAtUtc);

static UiSnapshot Snapshot(params UiElement[] elements) => SnapshotWithTruncation(false, elements);
static UiSnapshot SnapshotWithTruncation(bool truncated, params UiElement[] elements)
{
    var timestamp = DateTimeOffset.UnixEpoch;
    return new UiSnapshot(
        "snapshot-" + string.Join('-', elements.Select(item => item.Id)),
        timestamp,
        new UiWindow(
            elements.First().Id,
            "Private Window Title",
            100,
            "sample",
            123),
        elements.FirstOrDefault(item => item.State.Focused)?.Id,
        elements,
        truncated,
        12,
        1200);
}

static UiElement Element(
    string id,
    string? parentId,
    string role,
    string name = "",
    string? value = null,
    string automationId = "",
    bool password = false,
    bool focused = false,
    bool enabled = true,
    double? range = null,
    double? minimum = null,
    double? maximum = null,
    IReadOnlyList<UiActionKind>? actions = null,
    IReadOnlyList<string>? children = null) =>
    new(
        id,
        parentId,
        role,
        name,
        value,
        automationId,
        string.Empty,
        string.Empty,
        role,
        new UiBounds(1, 1, 10, 10),
        new UiElementState(
            enabled,
            false,
            focused,
            actions?.Count > 0,
            password,
            false,
            RangeValue: range,
            RangeMinimum: minimum,
            RangeMaximum: maximum),
        [],
        actions ?? [],
        children ?? [],
        parentId is null ? 0 : 1,
        100,
        123,
        [],
        "fingerprint-" + id);

static void True(bool value)
{
    if (!value) throw new InvalidOperationException("Expected true.");
}

static void False(bool value)
{
    if (value) throw new InvalidOperationException("Expected false.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Expected '{expected}', received '{actual}'.");
    }
}
