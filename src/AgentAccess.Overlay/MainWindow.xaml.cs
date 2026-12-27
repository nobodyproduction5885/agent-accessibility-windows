using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AgentAccess.Core;
using AgentAccess.DeveloperView;
using AgentAccess.Provider.Supervisor;
using Microsoft.Win32;

namespace AgentAccess.Overlay;

public partial class MainWindow : Window
{
    private const int MaximumRenderedItems = 10_000;
    private readonly IUiWindowSource _source;
    private readonly IProviderHealthSource? _healthSource;
    private readonly IProviderSnapshotMetadataSource? _metadataSource;
    private readonly IAsyncDisposable? _providerLifetime;
    private readonly HighlightWindow _highlight = new();
    private readonly DispatcherTimer _healthTimer;
    private readonly ObservableCollection<WindowChoice> _windows = new();
    private readonly ObservableCollection<SnapshotChoice> _snapshots = new();
    private readonly ObservableCollection<TreeNodeViewModel> _tree = new();
    private readonly ObservableCollection<AgentViewDiagnostic> _diagnostics = new();
    private readonly ObservableCollection<AgentViewSnapshotChange> _changes = new();
    private UiSnapshot? _currentSnapshot;
    private IReadOnlyList<AgentViewDiagnostic> _currentDiagnostics = [];
    private AgentViewSnapshotComparison? _comparison;
    private UiElement? _selectedElement;
    private int _busy;
    private readonly TaskCompletionSource _shutdownCompletion = new(
        TaskCreationOptions.RunContinuationsAsynchronously);

    public MainWindow()
        : this(CreateDefaultProvider(), enableHealthTimer: true)
    {
    }

    private MainWindow(
        ProviderSupervisor provider,
        bool enableHealthTimer)
        : this(
            provider,
            provider,
            provider,
            provider,
            enableHealthTimer)
    {
    }

    internal MainWindow(
        IUiWindowSource source,
        IProviderHealthSource? healthSource,
        IProviderSnapshotMetadataSource? metadataSource,
        IAsyncDisposable? providerLifetime,
        bool enableHealthTimer)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _healthSource = healthSource;
        _metadataSource = metadataSource;
        _providerLifetime = providerLifetime;
        InitializeComponent();

        WindowComboBox.ItemsSource = _windows;
        SnapshotListBox.ItemsSource = _snapshots;
        BaselineComboBox.ItemsSource = _snapshots;
        SemanticTreeView.ItemsSource = _tree;
        DiagnosticsGrid.ItemsSource = _diagnostics;
        DiffGrid.ItemsSource = _changes;
        RoleComboBox.ItemsSource = new[]
        {
            string.Empty,
            "button",
            "checkbox",
            "combobox",
            "custom",
            "edit",
            "list",
            "listitem",
            "menuitem",
            "pane",
            "tabitem",
            "treeitem",
            "window"
        };

        _healthTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _healthTimer.Tick += (_, _) => UpdateHealth();
        if (enableHealthTimer)
        {
            _healthTimer.Start();
        }

        Loaded += async (_, _) => await ReloadWindowsAsync(captureAfterReload: true);
        Closed += async (_, _) => await ShutdownAsync();
        ExportManifestTextBox.Text =
            "Default included: metadata, roles, state, bounds, patterns, actions, diagnostics, provider health, and hashed identities.\n\n"
            + "Default excluded: names, values, titles, credentials, authorization data, screenshots, OCR, raw UIA objects, runtime IDs, and stack traces.";
        UpdateHealth();
    }

    internal int VisibleTreeNodeCount => CountNodes(_tree);
    internal int DiagnosticCount => _diagnostics.Count;
    internal int SnapshotCount => _snapshots.Count;
    internal int WindowCount => _windows.Count;
    internal int ChangeCount => _changes.Count;
    internal ProviderHealthSnapshot? CurrentHealth => _healthSource?.Health;
    internal AgentViewSnapshotComparison? CurrentComparisonForTest => _comparison;
    internal IReadOnlyList<AgentViewSnapshotChange> ChangesForTest =>
        _changes.ToArray();
    internal HighlightWindow HighlightForTest => _highlight;
    internal bool HealthTimerEnabledForTest => _healthTimer.IsEnabled;
    internal Task ShutdownCompletionForTest => _shutdownCompletion.Task;
    internal string TreeSummaryForTest => TreeSummaryText.Text;
    internal IReadOnlyList<string> VisibleTreeElementIdsForTest =>
        FlattenNodes(_tree).Select(node => node.ElementId).ToArray();
    internal double LeftScrollableHeightForTest =>
        LeftPaneScrollViewer.ScrollableHeight;
    internal bool SplittersUsableForTest =>
        LeftGridSplitter.IsVisible
        && LeftGridSplitter.IsEnabled
        && RightGridSplitter.IsVisible
        && RightGridSplitter.IsEnabled;
    internal (double Left, double Center, double Right) PaneWidthsForTest =>
        (LeftPaneColumn.ActualWidth,
            CenterPaneColumn.ActualWidth,
            RightPaneColumn.ActualWidth);
    internal IReadOnlyList<(string Name, Control Control)>
        PrimaryKeyboardControlsForTest =>
        [
            ("target selection", WindowComboBox),
            ("reload", ReloadWindowsButton),
            ("capture", CaptureButton),
            ("highlight", HighlightCheckBox),
            ("topmost", TopmostCheckBox),
            ("snapshot history", SnapshotListBox),
            ("comparison baseline", BaselineComboBox),
            ("search", SearchTextBox),
            ("role filter", RoleComboBox),
            ("focused filter", FocusedCheckBox),
            ("enabled filter", EnabledCheckBox),
            ("changed-only filter", ChangedOnlyCheckBox),
            ("diagnostic filter", DiagnosticComboBox),
            ("clear filters", ClearFiltersButton),
            ("left splitter", LeftGridSplitter),
            ("semantic tree", SemanticTreeView),
            ("right splitter", RightGridSplitter),
            ("inspector tabs", InspectorTabControl)
        ];
    internal IReadOnlyList<(string Name, Control Control)>
        ExportKeyboardControlsForTest =>
        [
            ("name opt in", IncludeNamesCheckBox),
            ("value opt in", IncludeValuesCheckBox),
            ("export", ExportButton),
            ("export manifest", ExportManifestTextBox)
        ];
    internal Task ReloadForTestAsync() => ReloadWindowsAsync(false);
    internal Task CaptureForTestAsync() => CaptureSelectedAsync();
    internal void UpdateHealthForTest() => UpdateHealth();

    internal bool SelectElementForTest(string elementId)
    {
        if (_currentSnapshot?.Find(elementId) is not { } element)
        {
            ClearSelectionForTest();
            return false;
        }

        _selectedElement = element;
        var diagnostics = _currentDiagnostics
            .Where(item => string.Equals(
                item.ElementId,
                element.Id,
                StringComparison.Ordinal))
            .ToArray();
        DetailsTextBox.Text = FormatDetails(
            element,
            diagnostics,
            Metadata(_currentSnapshot));
        UpdateHighlight();
        return true;
    }

    internal void ClearSelectionForTest()
    {
        _selectedElement = null;
        _highlight.Clear();
        DetailsTextBox.Clear();
    }

    internal void SetChangedOnlyForTest(bool changedOnly)
    {
        ChangedOnlyCheckBox.IsChecked = changedOnly;
        RebuildView();
    }

    internal Control SelectInspectorControlForTest(string tab)
    {
        InspectorTabControl.SelectedItem = tab switch
        {
            "details" => DetailsTabItem,
            "diagnostics" => DiagnosticsTabItem,
            "comparison" => DiffTabItem,
            "export" => ExportTabItem,
            _ => throw new ArgumentOutOfRangeException(nameof(tab))
        };
        UpdateLayout();
        return tab switch
        {
            "details" => DetailsTextBox,
            "diagnostics" => DiagnosticsGrid,
            "comparison" => DiffGrid,
            "export" => ExportButton,
            _ => throw new ArgumentOutOfRangeException(nameof(tab))
        };
    }

    internal void SetPaneWidthsForTest(double left, double right)
    {
        LeftPaneColumn.Width = new GridLength(left);
        CenterPaneColumn.Width = new GridLength(1, GridUnitType.Star);
        RightPaneColumn.Width = new GridLength(right);
        UpdateLayout();
    }

    internal Task WriteDiagnosticForTestAsync(
        string path,
        AgentViewExportOptions options,
        DateTimeOffset createdAtUtc)
    {
        if (_currentSnapshot is null)
        {
            throw new InvalidOperationException(
                "A snapshot is required for diagnostic export.");
        }

        var bundle = AgentViewDiagnosticExporter.CreateBundle(
            _currentSnapshot,
            _currentDiagnostics,
            _healthSource?.Health,
            _comparison,
            options,
            createdAtUtc);
        return AgentViewDiagnosticFileWriter.WriteAsync(path, bundle);
    }

    private static ProviderSupervisor CreateDefaultProvider() =>
        new(ProviderSupervisorOptions.FromApplicationBaseDirectory());

    private async void ReloadWindowsButton_Click(
        object sender,
        RoutedEventArgs e) =>
        await ReloadWindowsAsync(captureAfterReload: false);

    private async void CaptureButton_Click(
        object sender,
        RoutedEventArgs e) =>
        await CaptureSelectedAsync();

    private async Task ReloadWindowsAsync(bool captureAfterReload)
    {
        if (!TryBeginBusy("Enumerating provider-isolated top-level windows..."))
        {
            return;
        }

        try
        {
            var previous = (WindowComboBox.SelectedItem as WindowChoice)
                ?.NativeWindowHandle;
            var windows = await _source.ListWindowsAsync();
            var choices = windows
                .Where(window => window.ProcessId != Environment.ProcessId)
                .Select(window => new WindowChoice(
                    window.NativeWindowHandle,
                    window.ProcessId,
                    window.ProcessName,
                    window.Title,
                    $"{window.ProcessName ?? "unknown"} — {window.Title} [{window.NativeWindowHandle}]"))
                .ToArray();
            _windows.Clear();
            foreach (var choice in choices)
            {
                _windows.Add(choice);
            }

            WindowComboBox.SelectedItem = previous is long handle
                ? _windows.FirstOrDefault(item =>
                    item.NativeWindowHandle == handle)
                : _windows.FirstOrDefault();
            StatusText.Text = $"Found {_windows.Count} target window(s).";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Window enumeration failed: {SafeMessage(ex)}";
        }
        finally
        {
            EndBusy();
        }

        if (captureAfterReload && WindowComboBox.SelectedItem is not null)
        {
            await CaptureSelectedAsync();
        }
    }

    private async Task CaptureSelectedAsync()
    {
        if (WindowComboBox.SelectedItem is not WindowChoice selected)
        {
            StatusText.Text = "Select one exact target window.";
            return;
        }

        if (!TryBeginBusy("Capturing through the isolated provider..."))
        {
            return;
        }

        _highlight.Clear();
        try
        {
            var snapshot = await _source.CaptureWindowAsync(
                selected.NativeWindowHandle);
            var choice = new SnapshotChoice(snapshot);
            _snapshots.Insert(0, choice);
            while (_snapshots.Count > 20)
            {
                _snapshots.RemoveAt(_snapshots.Count - 1);
            }

            SnapshotListBox.SelectedItem = choice;
            if (BaselineComboBox.SelectedItem is null
                && _snapshots.Count > 1)
            {
                BaselineComboBox.SelectedItem = _snapshots[1];
            }

            ShowSnapshot(snapshot);
            StatusText.Text =
                $"Captured {snapshot.Elements.Count} element(s)"
                + (snapshot.Truncated ? " with truncation" : string.Empty)
                + ".";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Capture failed: {SafeMessage(ex)}";
        }
        finally
        {
            EndBusy();
        }
    }

    private void ShowSnapshot(UiSnapshot snapshot)
    {
        _currentSnapshot = snapshot;
        _selectedElement = null;
        DetailsTextBox.Clear();
        _highlight.Clear();
        RebuildView();
    }

    private void RebuildView()
    {
        if (_currentSnapshot is null)
        {
            return;
        }

        ProviderSnapshotMetadata? metadata = null;
        _ = _metadataSource?.TryGetSnapshotMetadata(
            _currentSnapshot.Id,
            out metadata);
        _currentDiagnostics = AgentViewDiagnostics.Analyze(
            _currentSnapshot,
            metadata,
            _healthSource?.Health);
        _comparison = BaselineComboBox.SelectedItem is SnapshotChoice baseline
            && !string.Equals(
                baseline.Snapshot.Id,
                _currentSnapshot.Id,
                StringComparison.Ordinal)
                ? AgentViewSnapshotComparer.Compare(
                    baseline.Snapshot,
                    _currentSnapshot,
                    Metadata(baseline.Snapshot),
                    metadata)
                : null;
        var changedIds = _comparison?.Changes
            .Select(change => change.ElementId)
            .ToHashSet(StringComparer.Ordinal);
        var tree = AgentViewTreeBuilder.Build(
            _currentSnapshot,
            _currentDiagnostics,
            CurrentFilter(),
            changedIds);
        Replace(
            _tree,
            tree.Roots.Select(node => new TreeNodeViewModel(node)));
        Replace(
            _diagnostics,
            _currentDiagnostics.Where(diagnostic =>
                string.IsNullOrWhiteSpace(DiagnosticText())
                || diagnostic.Code.Contains(
                    DiagnosticText(),
                    StringComparison.OrdinalIgnoreCase))
                .Take(MaximumRenderedItems));
        Replace(
            _changes,
            _comparison?.Changes ?? []);
        TreeSummaryText.Text =
            $"Snapshot {_currentSnapshot.Id} • {tree.VisibleElements}/{tree.TotalElements} visible"
            + $" • {tree.MatchedElements} direct match(es)"
            + (tree.Truncated ? " • view bounded" : string.Empty)
            + $" • {_diagnostics.Count} diagnostic(s)"
            + (_comparison is null
                ? string.Empty
                : $" • {_comparison.Changes.Count} A/B change(s)");
        RefreshExportManifest();
    }

    private AgentViewFilter CurrentFilter() =>
        new(
            SearchTextBox.Text,
            RoleText(),
            EnabledCheckBox.IsChecked,
            FocusedCheckBox.IsChecked,
            DiagnosticCode: DiagnosticText(),
            ChangedOnly: ChangedOnlyCheckBox.IsChecked == true,
            MaxNodes: MaximumRenderedItems);

    private void SnapshotListBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (SnapshotListBox.SelectedItem is SnapshotChoice choice)
        {
            ShowSnapshot(choice.Snapshot);
        }
    }

    private void SearchTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        if (IsInitialized) RebuildView();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) RebuildView();
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) RebuildView();
    }

    private void Filter_KeyUp(object sender, KeyEventArgs e)
    {
        if (IsInitialized) RebuildView();
    }

    private void ClearFiltersButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        SearchTextBox.Clear();
        RoleComboBox.SelectedIndex = 0;
        RoleComboBox.Text = string.Empty;
        FocusedCheckBox.IsChecked = null;
        EnabledCheckBox.IsChecked = null;
        ChangedOnlyCheckBox.IsChecked = false;
        DiagnosticComboBox.Text = string.Empty;
        RebuildView();
    }

    private void SemanticTreeView_SelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        if (_currentSnapshot is null
            || e.NewValue is not TreeNodeViewModel node)
        {
            ClearSelectionForTest();
            return;
        }

        _ = SelectElementForTest(node.ElementId);
    }

    private void HighlightCheckBox_Changed(
        object sender,
        RoutedEventArgs e) => UpdateHighlight();

    private void UpdateHighlight()
    {
        if (HighlightCheckBox.IsChecked != true
            || _currentSnapshot is null
            || _selectedElement is null)
        {
            _highlight.Clear();
            return;
        }

        _ = _highlight.ShowElement(
            _currentSnapshot,
            _selectedElement,
            Metadata(_currentSnapshot),
            _healthSource?.Health);
    }

    private async void ExportButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentSnapshot is null)
        {
            StatusText.Text = "Capture a snapshot before exporting diagnostics.";
            return;
        }

        var includeNames = IncludeNamesCheckBox.IsChecked == true;
        var includeValues = IncludeValuesCheckBox.IsChecked == true;
        if ((includeNames || includeValues)
            && MessageBox.Show(
                this,
                "This opt-in export includes bounded UI text. Password values remain excluded. Continue?",
                "Confirm diagnostic text export",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = "agentaccess-diagnostic-"
                + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss")
                + ".json"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var bundle = AgentViewDiagnosticExporter.CreateBundle(
                _currentSnapshot,
                _currentDiagnostics,
                _healthSource?.Health,
                _comparison,
                new AgentViewExportOptions(
                    includeNames,
                    includeValues));
            await AgentViewDiagnosticFileWriter.WriteAsync(
                dialog.FileName,
                bundle);
            ExportManifestTextBox.Text = FormatManifest(bundle);
            StatusText.Text = "Diagnostic JSON exported with the displayed field manifest.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Diagnostic export failed: {SafeMessage(ex)}";
        }
    }

    private void RefreshExportManifest()
    {
        if (_currentSnapshot is null)
        {
            return;
        }

        var bundle = AgentViewDiagnosticExporter.CreateBundle(
            _currentSnapshot,
            _currentDiagnostics,
            _healthSource?.Health,
            _comparison,
            new AgentViewExportOptions(
                IncludeNamesCheckBox.IsChecked == true,
                IncludeValuesCheckBox.IsChecked == true));
        ExportManifestTextBox.Text = FormatManifest(bundle);
    }

    private static string FormatManifest(AgentViewDiagnosticBundle bundle) =>
        "Included\n- " + string.Join("\n- ", bundle.IncludedFields)
        + "\n\nExcluded\n- "
        + string.Join("\n- ", bundle.ExcludedFields)
        + $"\n\nElements: {bundle.Elements.Count}"
        + $"\nDiagnostics: {bundle.Diagnostics.Count}"
        + $"\nTruncated: {bundle.ExportTruncated}";

    private void UpdateHealth()
    {
        if (_healthSource is null)
        {
            HealthTextBlock.Text = "Provider health unavailable.";
            return;
        }

        var health = _healthSource.Health;
        HealthTextBlock.Text =
            $"State: {health.State}\n"
            + $"Generation: {health.Generation}\n"
            + $"Worker PID: {health.WorkerProcessId?.ToString() ?? "none"}\n"
            + $"Requests: {health.ActiveRequests}\n"
            + $"Observations: {health.ActiveObservations}\n"
            + $"Restarts: {health.RestartCount}\n"
            + $"Budget left: {health.RestartBudgetRemaining}\n"
            + $"Last failure: {health.LastFailureCode ?? "none"}\n"
            + $"Last heartbeat: {health.LastHeartbeatUtc?.ToString("O") ?? "none"}";
        if (_currentSnapshot is not null
            && Metadata(_currentSnapshot) is { } metadata
            && (metadata.Generation != health.Generation
                || health.State != ProviderSupervisorState.Ready))
        {
            _highlight.Clear();
        }
        else if (_highlight.IsVisible)
        {
            UpdateHighlight();
        }
    }

    private ProviderSnapshotMetadata? Metadata(UiSnapshot snapshot)
    {
        ProviderSnapshotMetadata? metadata = null;
        _ = _metadataSource?.TryGetSnapshotMetadata(snapshot.Id, out metadata);
        return metadata;
    }

    private static string FormatDetails(
        UiElement element,
        IReadOnlyList<AgentViewDiagnostic> diagnostics,
        ProviderSnapshotMetadata? metadata)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"ID: {element.Id}");
        builder.AppendLine($"Parent: {element.ParentId ?? "none"}");
        builder.AppendLine($"Role: {element.Role}");
        builder.AppendLine($"Name: {element.Name}");
        builder.AppendLine($"Value: {(element.State.Password ? "[redacted password]" : element.Value ?? "none")}");
        builder.AppendLine($"Automation ID: {element.AutomationId}");
        builder.AppendLine($"Class: {element.ClassName}");
        builder.AppendLine($"Framework: {element.FrameworkId}");
        builder.AppendLine($"Bounds: {element.Bounds}");
        builder.AppendLine($"Depth: {element.Depth}");
        builder.AppendLine($"State: {element.State}");
        builder.AppendLine($"Patterns: {string.Join(", ", element.SupportedPatterns)}");
        builder.AppendLine($"Actions: {string.Join(", ", element.SupportedActions)}");
        builder.AppendLine($"Children: {element.Children.Count}");
        builder.AppendLine($"Provider generation: {metadata?.Generation.ToString() ?? "unknown"}");
        builder.AppendLine($"Action-capable: {metadata?.ActionCapable.ToString() ?? "unknown"}");
        builder.AppendLine();
        builder.AppendLine("Diagnostics:");
        foreach (var diagnostic in diagnostics)
        {
            builder.AppendLine($"- {diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
        }

        return builder.ToString();
    }

    private bool TryBeginBusy(string status)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0)
        {
            return false;
        }

        ReloadWindowsButton.IsEnabled = false;
        CaptureButton.IsEnabled = false;
        WindowComboBox.IsEnabled = false;
        StatusText.Text = status;
        return true;
    }

    private void EndBusy()
    {
        ReloadWindowsButton.IsEnabled = true;
        CaptureButton.IsEnabled = true;
        WindowComboBox.IsEnabled = true;
        Volatile.Write(ref _busy, 0);
    }

    private void TopmostCheckBox_Changed(
        object sender,
        RoutedEventArgs e) =>
        Topmost = TopmostCheckBox.IsChecked == true;

    private string RoleText() =>
        (RoleComboBox.Text ?? string.Empty).Trim();

    private string DiagnosticText() =>
        (DiagnosticComboBox.Text ?? string.Empty).Trim();

    private async Task ShutdownAsync()
    {
        try
        {
            _healthTimer.Stop();
            _highlight.Close();
            if (_providerLifetime is not null)
            {
                try
                {
                    await _providerLifetime.DisposeAsync();
                }
                catch
                {
                    // Window shutdown remains prompt; provider health owns details.
                }
            }
        }
        finally
        {
            _shutdownCompletion.TrySetResult();
        }
    }

    private static string SafeMessage(Exception exception) =>
        exception is TimeoutException
            ? "The provider operation exceeded its bounded deadline."
            : exception.Message.Length <= 240
                ? exception.Message
                : exception.Message[..240];

    private static void Replace<T>(
        ObservableCollection<T> collection,
        IEnumerable<T> values)
    {
        collection.Clear();
        foreach (var value in values)
        {
            collection.Add(value);
        }
    }

    private static int CountNodes(IEnumerable<TreeNodeViewModel> nodes) =>
        nodes.Sum(node => 1 + CountNodes(node.Children));

    private static IEnumerable<TreeNodeViewModel> FlattenNodes(
        IEnumerable<TreeNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in FlattenNodes(node.Children))
            {
                yield return child;
            }
        }
    }
}

internal sealed record WindowChoice(
    long NativeWindowHandle,
    int ProcessId,
    string? ProcessName,
    string Title,
    string Display);

internal sealed record SnapshotChoice(UiSnapshot Snapshot)
{
    public string Display =>
        $"{Snapshot.CapturedAtUtc:HH:mm:ss} • {Snapshot.Elements.Count} elements"
        + (Snapshot.Truncated ? " • truncated" : string.Empty);
}

internal sealed class TreeNodeViewModel
{
    public TreeNodeViewModel(AgentViewTreeNode node)
    {
        ElementId = node.ElementId;
        Role = node.Role;
        DisplayName = string.IsNullOrWhiteSpace(node.Name)
            ? string.IsNullOrWhiteSpace(node.AutomationId)
                ? "(unnamed)"
                : $"#{node.AutomationId}"
            : node.Name;
        Diagnostics = node.Diagnostics;
        DiagnosticBadge = node.Diagnostics.Count == 0
            ? string.Empty
            : $"[{node.Diagnostics.Count}]";
        Children = new ObservableCollection<TreeNodeViewModel>(
            node.Children.Select(child => new TreeNodeViewModel(child)));
    }

    public string ElementId { get; }
    public string Role { get; }
    public string DisplayName { get; }
    public string DiagnosticBadge { get; }
    public IReadOnlyList<AgentViewDiagnostic> Diagnostics { get; }
    public ObservableCollection<TreeNodeViewModel> Children { get; }
}
