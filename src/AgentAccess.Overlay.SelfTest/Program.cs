using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AgentAccess.Core;
using AgentAccess.DeveloperView;
using AgentAccess.Overlay;

var completion = new TaskCompletionSource<int>(
    TaskCreationOptions.RunContinuationsAsynchronously);
var thread = new Thread(() =>
{
    try
    {
        completion.TrySetResult(new HeadedAcceptance().Run());
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        completion.TrySetResult(1);
    }
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
Environment.ExitCode = await completion.Task;

internal sealed class HeadedAcceptance
{
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private static readonly TimeSpan WindowTimeout = TimeSpan.FromSeconds(15);
    private readonly List<string> _failures = [];
    private int _passed;
    private int _total;
    private Process? _ownedTarget;
    private Process? _ownedAgentView;
    private MainWindow? _window;

    public int Run()
    {
        try
        {
            RunDeterministicWindowAcceptance();
            RunCloseAndTimerAcceptance();
            RunReleaseProcessAcceptance();
        }
        catch (Exception ex)
        {
            _failures.Add("acceptance fixture: " + ex.Message);
            Console.Error.WriteLine("FAIL acceptance fixture: " + ex.Message);
        }
        finally
        {
            CloseOwnedWindow();
            CloseOwnedProcess(_ownedAgentView);
            CloseOwnedProcess(_ownedTarget);
        }

        Console.WriteLine(
            $"Headed Agent View acceptance: {_passed}/{_total} passed");
        if (_failures.Count == 0)
        {
            return 0;
        }

        foreach (var failure in _failures)
        {
            Console.Error.WriteLine("FAILED " + failure);
        }

        return 1;
    }

    private void RunDeterministicWindowAcceptance()
    {
        _ownedTarget = StartProduct("AgentAccess.SampleTarget");
        var targetHandle = WaitForMainWindow(_ownedTarget, WindowTimeout);
        var targetBounds = NativeMethods.WindowBounds(targetHandle);
        var (snapshotA, snapshotB) = CreateComparisonSnapshots(
            _ownedTarget.Id,
            targetHandle,
            targetBounds);
        var provider = new FakeProvider(
            _ownedTarget.Id,
            targetHandle,
            snapshotA,
            generation: 1);
        _window = new MainWindow(
            provider,
            provider,
            provider,
            provider,
            enableHealthTimer: true);
        _window.Show();
        PumpUntil(() => _window.SnapshotCount == 1, WindowTimeout);
        var viewHandle = new WindowInteropHelper(_window).Handle;

        Test("actual Release SampleTarget window", () =>
        {
            True(_ownedTarget is { HasExited: false });
            True(targetHandle != 0);
            True(NativeMethods.IsWindow(targetHandle));
        });
        Test("actual headed Agent View window and isolated capture", () =>
        {
            True(viewHandle != 0);
            True(NativeMethods.IsWindow(viewHandle));
            Equal(1, _window.WindowCount);
            Equal(1, _window.SnapshotCount);
            True(_window.VisibleTreeNodeCount >= 2);
            Equal(ProviderSupervisorState.Ready, _window.CurrentHealth?.State);
        });
        Test("actual system DPI recorded", () =>
        {
            var dpi = NativeMethods.GetDpiForWindow(viewHandle);
            var visualScale = VisualTreeHelper.GetDpi(_window).DpiScaleX;
            True(dpi >= 96);
            Near(dpi / 96d, visualScale, 0.03);
            Console.WriteLine(
                $"INFO Agent View DPI {dpi} ({visualScale * 100:F0}% actual system scale)");
        });
        Test("minimum size preserves three usable panes", () =>
        {
            Equal(980d, _window.MinWidth);
            Equal(620d, _window.MinHeight);
            _window.Width = _window.MinWidth;
            _window.Height = _window.MinHeight;
            PumpLayout(_window);
            var widths = _window.PaneWidthsForTest;
            True(widths.Left >= 220);
            True(widths.Center >= 360);
            True(widths.Right >= 300);
            True(_window.SplittersUsableForTest);
        });
        Test("splitters and common logical layouts remain usable", () =>
        {
            _window.Width = 1420;
            _window.Height = 900;
            _window.SetPaneWidthsForTest(240, 320);
            PumpLayout(_window);
            var narrow = _window.PaneWidthsForTest;
            _window.SetPaneWidthsForTest(340, 400);
            PumpLayout(_window);
            var wide = _window.PaneWidthsForTest;
            True(wide.Left > narrow.Left);
            True(wide.Right > narrow.Right);
            True(wide.Center >= 360);

            foreach (var size in new[]
            {
                (Width: 980d, Height: 620d),
                (Width: 1200d, Height: 700d),
                (Width: 1420d, Height: 900d)
            })
            {
                _window.Width = size.Width;
                _window.Height = size.Height;
                PumpLayout(_window);
                var current = _window.PaneWidthsForTest;
                True(current.Left >= 220);
                True(current.Center >= 360);
                True(current.Right >= 300);
            }
        });
        Test("minimum-size scrolling keeps core controls reachable", () =>
        {
            _window.Width = _window.MinWidth;
            _window.Height = _window.MinHeight;
            PumpLayout(_window);
            True(_window.LeftScrollableHeightForTest > 0);
            foreach (var (_, control) in _window.PrimaryKeyboardControlsForTest)
            {
                True(control.IsVisible);
                True(control.IsEnabled);
            }
            True(_window.SelectInspectorControlForTest("export").IsVisible);
        });
        Test("logical keyboard journey reaches primary workspace", () =>
        {
            FocusJourney(_window.PrimaryKeyboardControlsForTest);
        });
        Test("logical keyboard journey reaches inspector and export", () =>
        {
            foreach (var tab in new[]
            {
                "details",
                "diagnostics",
                "comparison",
                "export"
            })
            {
                var control = _window.SelectInspectorControlForTest(tab);
                True(control.Focus());
                PumpLayout(_window);
                True(control.IsKeyboardFocusWithin);
            }

            FocusJourney(_window.ExportKeyboardControlsForTest);
        });
        Test("interactive controls expose visible keyboard focus", () =>
        {
            foreach (var (name, control) in _window.PrimaryKeyboardControlsForTest
                .Concat(_window.ExportKeyboardControlsForTest))
            {
                True(control.Focusable, name + " is not focusable.");
                True(
                    KeyboardNavigation.GetIsTabStop(control)
                        || control is ComboBox { IsEditable: true }
                        || control is TabControl,
                    name + " is not in keyboard tab traversal.");
                control.BringIntoView();
                PumpLayout(_window);
                _ = control.Focus();
                _ = Keyboard.Focus(control);
                PumpLayout(_window);
                True(
                    control.IsKeyboardFocusWithin,
                    name + " did not expose keyboard focus.");
            }
        });
        Test("Escape does not terminate Agent View or its target", () =>
        {
            var source = PresentationSource.FromVisual(_window)
                ?? throw new InvalidOperationException(
                    "Agent View presentation source was unavailable.");
            foreach (var routedEvent in new[]
            {
                Keyboard.PreviewKeyDownEvent,
                Keyboard.KeyDownEvent
            })
            {
                _window.RaiseEvent(new KeyEventArgs(
                    Keyboard.PrimaryDevice,
                    source,
                    Environment.TickCount,
                    Key.Escape)
                {
                    RoutedEvent = routedEvent
                });
            }
            PumpLayout(_window);
            True(_window.IsVisible);
            True(_ownedTarget is { HasExited: false });
        });
        Test("live UI Automation exposes required named controls", () =>
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tab in new[]
            {
                "details",
                "diagnostics",
                "comparison",
                "export"
            })
            {
                _ = _window.SelectInspectorControlForTest(tab);
                var query = Task.Run(() => AutomationNames(viewHandle));
                PumpUntil(() => query.IsCompleted, WindowTimeout);
                names.UnionWith(query.GetAwaiter().GetResult());
            }

            foreach (var required in new[]
            {
                "Target window",
                "Capture selected target",
                "Retained snapshots",
                "Agent semantic tree",
                "Changed elements only filter",
                "Snapshot comparison changes",
                "Export diagnostic JSON"
            })
            {
                True(
                    names.Contains(required),
                    "Missing UI Automation name: " + required);
            }
        });

        var highlight = _window.HighlightForTest;
        var elementA = snapshotA.Find("renamed")
            ?? throw new InvalidOperationException("Synthetic element missing.");
        var metadataA = provider.Metadata(snapshotA.Id);
        Test("highlight exact binding succeeds", () =>
        {
            True(_window.SelectElementForTest(elementA.Id));
            PumpLayout(_window);
            True(highlight.IsVisible);
            Equal(snapshotA.Id, metadataA.SnapshotId);
            Equal(metadataA.Generation, provider.Health.Generation);
            Equal(snapshotA.Window.ProcessId, elementA.ProcessId);
            Equal(snapshotA.Window.NativeWindowHandle, elementA.NativeWindowHandle);
        });
        Test("highlight is click-through no-activate tool window", () =>
        {
            var style = highlight.ExtendedStyleForTest;
            True((style & WsExTransparent) != 0);
            True((style & WsExNoActivate) != 0);
            True((style & WsExToolWindow) != 0);
            True(!highlight.ShowInTaskbar);
            True(!highlight.ShowActivated);
            True(!highlight.Focusable);
            True(!highlight.IsHitTestVisible);
        });
        Test("highlight show and move preserve activation and focus", () =>
        {
            var focusControl = _window.PrimaryKeyboardControlsForTest[0].Control;
            True(focusControl.Focus(), "Target selector did not accept focus.");
            PumpLayout(_window);
            True(
                focusControl.IsKeyboardFocusWithin,
                "Target selector lost focus before highlight movement.");

            var foreground = NativeMethods.GetForegroundWindow();
            var focusedElement = Keyboard.FocusedElement;
            True(focusedElement is not null);
            True(_window.SelectElementForTest(elementA.Id));
            Equal(foreground, NativeMethods.GetForegroundWindow());
            Equal(focusedElement, Keyboard.FocusedElement);
            var beforeMove = highlight.NativeBoundsForTest;
            True(_window.SelectElementForTest("value"));
            Equal(foreground, NativeMethods.GetForegroundWindow());
            Equal(focusedElement, Keyboard.FocusedElement);
            True(
                highlight.NativeBoundsForTest != beforeMove,
                "Highlight bounds did not move with the selected element.");
        });
        Test("highlight bounds match selected physical bounds", () =>
        {
            True(highlight.ShowElement(
                snapshotA,
                elementA,
                metadataA,
                provider.Health));
            PumpLayout(_window);
            var actual = highlight.NativeBoundsForTest;
            Equal((int)Math.Floor(elementA.Bounds.X - 3), actual.Left);
            Equal((int)Math.Floor(elementA.Bounds.Y - 3), actual.Top);
            Equal((int)Math.Ceiling(elementA.Bounds.Width + 6), actual.Width);
            Equal((int)Math.Ceiling(elementA.Bounds.Height + 6), actual.Height);
        });
        Test("wrong process produces no highlight", () =>
        {
            var wrong = snapshotA with
            {
                Window = snapshotA.Window with
                {
                    ProcessId = snapshotA.Window.ProcessId + 1
                }
            };
            False(highlight.ShowElement(
                wrong,
                wrong.Find(elementA.Id)!,
                Metadata(wrong, 1),
                provider.Health));
            False(highlight.IsVisible);
        });
        Test("wrong native handle produces no highlight", () =>
        {
            var wrong = ReplaceElement(
                snapshotA,
                elementA.Id,
                item => item with
                {
                    NativeWindowHandle = item.NativeWindowHandle + 1
                },
                "snapshot-wrong-handle");
            False(highlight.ShowElement(
                wrong,
                wrong.Find(elementA.Id)!,
                Metadata(wrong, 1),
                provider.Health));
            False(highlight.IsVisible);
        });
        Test("stale snapshot produces no highlight", () =>
        {
            False(highlight.ShowElement(
                snapshotA,
                elementA,
                metadataA with { SnapshotId = "stale" },
                provider.Health));
            False(highlight.ShowElement(
                snapshotA,
                elementA,
                null,
                provider.Health));
            False(highlight.IsVisible);
        });
        Test("stale generation and non-ready provider produce no highlight", () =>
        {
            False(highlight.ShowElement(
                snapshotA,
                elementA,
                metadataA,
                Health(2, ProviderSupervisorState.Ready)));
            False(highlight.ShowElement(
                snapshotA,
                elementA,
                metadataA,
                Health(1, ProviderSupervisorState.Restarting)));
            False(highlight.IsVisible);
        });
        Test("offscreen element produces no highlight", () =>
        {
            var offscreen = ReplaceElement(
                snapshotA,
                elementA.Id,
                item => item with
                {
                    State = item.State with { Offscreen = true }
                },
                "snapshot-offscreen");
            False(highlight.ShowElement(
                offscreen,
                offscreen.Find(elementA.Id)!,
                Metadata(offscreen, 1),
                provider.Health));
            False(highlight.IsVisible);
        });
        Test("empty bounds produce no highlight", () =>
        {
            var empty = ReplaceElement(
                snapshotA,
                elementA.Id,
                item => item with { Bounds = new UiBounds(0, 0, 0, 0) },
                "snapshot-empty");
            False(highlight.ShowElement(
                empty,
                empty.Find(elementA.Id)!,
                Metadata(empty, 1),
                provider.Health));
            False(highlight.IsVisible);
        });
        Test("missing element produces no highlight", () =>
        {
            False(highlight.ShowElement(
                snapshotA,
                elementA with { Id = "missing" },
                metadataA,
                provider.Health));
            False(highlight.IsVisible);
        });
        Test("selection clear removes highlight", () =>
        {
            True(_window.SelectElementForTest(elementA.Id));
            True(highlight.IsVisible);
            _window.ClearSelectionForTest();
            False(highlight.IsVisible);
        });
        Test("recapture removes highlight and invalidates selection", () =>
        {
            True(_window.SelectElementForTest(elementA.Id));
            True(highlight.IsVisible);
            provider.SetSnapshot(snapshotB, generation: 2);
            _window.CaptureForTestAsync().GetAwaiter().GetResult();
            PumpLayout(_window);
            False(highlight.IsVisible);
            Equal(2, _window.SnapshotCount);
        });
        Test("comparison grid presents every required bounded category", () =>
        {
            var comparison = _window.CurrentComparisonForTest
                ?? throw new InvalidOperationException("Comparison missing.");
            True(_window.SelectInspectorControlForTest("comparison").IsVisible);
            True(comparison.WorkerGenerationChanged);
            HasChange(comparison, "added", AgentViewSnapshotChangeKind.Added, "element");
            HasChange(comparison, "removed", AgentViewSnapshotChangeKind.Removed, "element");
            HasField(comparison, "moved", "parent");
            HasField(comparison, "moved", "order");
            HasField(comparison, "renamed", "name");
            HasField(comparison, "value", "value");
            HasField(comparison, "state", "state");
            HasField(comparison, "relation", "children");
            HasField(comparison, "pattern", "patterns");
            HasField(comparison, "pattern", "actions");
            True(comparison.Changes.Any(change =>
                change.Fields.Contains("providerGeneration")));
            True(_window.ChangeCount <= 5000);
        });
        Test("changed-only filter shows only changed elements and ancestors", () =>
        {
            _window.SetChangedOnlyForTest(true);
            var ids = _window.VisibleTreeElementIdsForTest;
            True(ids.Contains("root"));
            True(ids.Contains("added"));
            True(ids.Contains("renamed"));
            False(ids.Contains("unchanged"));
            False(ids.Contains("removed"));
            True(ids.Count <= _window.ChangeCount + 1);
            _window.SetChangedOnlyForTest(false);
        });
        Test("generation loss and restart remove highlight", () =>
        {
            True(_window.SelectElementForTest("renamed"));
            True(highlight.IsVisible);
            provider.SetHealth(3, ProviderSupervisorState.Restarting);
            _window.UpdateHealthForTest();
            False(highlight.IsVisible);
            provider.SetHealth(2, ProviderSupervisorState.Ready);
        });
        Test("highlight is excluded from target enumeration", () =>
        {
            True(_window.SelectElementForTest("renamed"));
            True(highlight.IsVisible);
            provider.AdditionalWindows =
            [
                new UiWindowCandidate(
                    highlight.NativeHandleForTest.ToInt64(),
                    Environment.ProcessId,
                    "AgentAccess.Overlay",
                    "Highlight"),
                new UiWindowCandidate(
                    viewHandle.ToInt64(),
                    Environment.ProcessId,
                    "AgentAccess.Overlay",
                    "Agent View")
            ];
            _window.ReloadForTestAsync().GetAwaiter().GetResult();
            Equal(1, _window.WindowCount);
        });

        var current = snapshotB;
        var fixedTime = DateTimeOffset.Parse("2026-08-22T00:00:00Z");
        Test("default graphical export excludes UI and private data", () =>
        {
            var bundle = AgentViewDiagnosticExporter.CreateBundle(
                current,
                [],
                provider.Health,
                _window.CurrentComparisonForTest,
                new AgentViewExportOptions(),
                fixedTime);
            True(bundle.Elements.All(item => item.Name is null));
            True(bundle.Elements.All(item => item.Value is null));
            True(bundle.ExcludedFields.Contains("windowTitles"));
            True(bundle.ExcludedFields.Contains("clientCredentials"));
            True(bundle.ExcludedFields.Contains("authorizationStore"));
            True(bundle.ExcludedFields.Contains("screenshots"));
            True(bundle.ExcludedFields.Contains("ocrText"));
            True(bundle.ExcludedFields.Contains("rawUiaObjects"));
            True(bundle.ExcludedFields.Contains("rawRuntimeIds"));
            True(bundle.ExcludedFields.Contains("stackTraces"));
            True(bundle.ExcludedFields.Contains("unrelatedEnvironmentData"));
            var json = AgentViewDiagnosticExporter.Serialize(bundle);
            False(json.Contains(current.Window.Title, StringComparison.Ordinal));
            False(json.Contains(ComparisonName, StringComparison.Ordinal));
            False(json.Contains(ComparisonValue, StringComparison.Ordinal));
        });
        Test("name opt-in is non-password and bounded", () =>
        {
            var bundle = AgentViewDiagnosticExporter.CreateBundle(
                current,
                [],
                options: new AgentViewExportOptions(
                    IncludeElementNames: true),
                createdAtUtc: fixedTime);
            var renamed = bundle.Elements.Single(item => item.ElementId == "renamed");
            var password = bundle.Elements.Single(item => item.ElementId == "password");
            Equal(512, renamed.Name?.Length);
            True(renamed.Name!.StartsWith("Allowed Name", StringComparison.Ordinal));
            True(renamed.Value is null);
            True(password.Name is null);
        });
        Test("value opt-in is non-password and bounded", () =>
        {
            var bundle = AgentViewDiagnosticExporter.CreateBundle(
                current,
                [],
                options: new AgentViewExportOptions(
                    IncludeElementValues: true),
                createdAtUtc: fixedTime);
            var value = bundle.Elements.Single(item => item.ElementId == "value");
            var password = bundle.Elements.Single(item => item.ElementId == "password");
            Equal(1024, value.Value?.Length);
            True(value.Value!.StartsWith("Allowed Value", StringComparison.Ordinal));
            True(value.Name is null);
            True(password.Value is null);
        });
        Test("combined opt-in remains bounded and password-proof", () =>
        {
            const string passwordSentinel = "SYNTHETIC_PASSWORD_SENTINEL";
            var adversarial = ReplaceElement(
                current,
                "password",
                item => item with { Value = passwordSentinel },
                "snapshot-password-adversarial");
            var bundle = AgentViewDiagnosticExporter.CreateBundle(
                adversarial,
                [],
                options: new AgentViewExportOptions(true, true),
                createdAtUtc: fixedTime);
            True(bundle.Elements.All(item =>
                item.Name is null || item.Name.Length <= 512));
            True(bundle.Elements.All(item =>
                item.Value is null || item.Value.Length <= 1024));
            var password = bundle.Elements.Single(item => item.ElementId == "password");
            True(password.Name is null);
            True(password.Value is null);
            False(AgentViewDiagnosticExporter.Serialize(bundle).Contains(
                passwordSentinel,
                StringComparison.Ordinal));
        });
        Test("diagnostic JSON generation and file writing are deterministic", () =>
        {
            var bundle = AgentViewDiagnosticExporter.CreateBundle(
                current,
                [],
                provider.Health,
                _window.CurrentComparisonForTest,
                new AgentViewExportOptions(),
                fixedTime);
            var first = AgentViewDiagnosticExporter.Serialize(bundle);
            var second = AgentViewDiagnosticExporter.Serialize(bundle);
            Equal(first, second);
            using (JsonDocument.Parse(first))
            {
            }

            var directory = Path.Combine(
                Path.GetTempPath(),
                "agentaccess-headed-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(
                directory,
                "agentaccess-diagnostic-headed.json");
            try
            {
                _window.WriteDiagnosticForTestAsync(
                    path,
                    new AgentViewExportOptions(),
                    fixedTime).GetAwaiter().GetResult();
                var written = File.ReadAllText(path);
                using var document = JsonDocument.Parse(written);
                Equal(fixedTime, document.RootElement
                    .GetProperty("createdAtUtc")
                    .GetDateTimeOffset());
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        });
        Test("large tree filters diagnostics and comparison stay bounded", () =>
        {
            var large = CreateLargeSnapshot(
                _ownedTarget.Id,
                targetHandle,
                targetBounds,
                10_001);
            provider.SetSnapshot(large, generation: 2);
            _window.SetChangedOnlyForTest(false);
            var stopwatch = Stopwatch.StartNew();
            _window.CaptureForTestAsync().GetAwaiter().GetResult();
            PumpLayout(_window);
            var fullTreeCount = _window.VisibleTreeNodeCount;
            var fullDiagnosticCount = _window.DiagnosticCount;
            var fullChangeCount = _window.ChangeCount;
            var fullSummary = _window.TreeSummaryForTest;
            _window.SetChangedOnlyForTest(true);
            PumpLayout(_window);
            stopwatch.Stop();
            True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(10),
                "Large journey exceeded ten seconds.");
            True(fullTreeCount <= 10_000, "Tree rendering was not bounded.");
            True(fullDiagnosticCount <= 10_000, "Diagnostics were not bounded.");
            True(fullChangeCount <= 5000, "Comparison was not bounded.");
            True(fullSummary.Contains(
                "view bounded",
                StringComparison.Ordinal),
                "The full large-tree view did not report its bound.");
            True(
                _window.VisibleTreeNodeCount <= fullTreeCount,
                "Changed-only filtering expanded the large tree.");
            Console.WriteLine(
                $"INFO large Agent View journey {stopwatch.Elapsed.TotalMilliseconds:F0} ms");
            _window.SetChangedOnlyForTest(false);
        });
        Test("target close removes highlight", () =>
        {
            True(_window.SelectElementForTest("node-0"));
            True(highlight.IsVisible);
            True(_ownedTarget.CloseMainWindow());
            True(_ownedTarget.WaitForExit(5000));
            _window.UpdateHealthForTest();
            PumpLayout(_window);
            False(highlight.IsVisible);
        });
        Test("normal Agent View close stops highlight timer and lifetime", () =>
        {
            SystemCommands.CloseWindow(_window);
            PumpUntil(
                () => _window.ShutdownCompletionForTest.IsCompleted,
                TimeSpan.FromSeconds(5));
            False(_window.HealthTimerEnabledForTest);
            True(highlight.IsClosedForTest);
            True(provider.Disposed);
        });

        _window = null;
        _ownedTarget.Dispose();
        _ownedTarget = null;
    }

    private void RunCloseAndTimerAcceptance()
    {
        _ownedTarget = StartProduct("AgentAccess.SampleTarget");
        var targetHandle = WaitForMainWindow(_ownedTarget, WindowTimeout);
        var bounds = NativeMethods.WindowBounds(targetHandle);
        var snapshot = CreateSimpleSnapshot(
            "close-snapshot",
            _ownedTarget.Id,
            targetHandle,
            bounds);
        var provider = new FakeProvider(
            _ownedTarget.Id,
            targetHandle,
            snapshot,
            generation: 7);
        _window = new MainWindow(
            provider,
            provider,
            provider,
            provider,
            enableHealthTimer: true);
        _window.Show();
        PumpUntil(() => _window.SnapshotCount == 1, WindowTimeout);
        Test("Agent View close removes a visible highlight", () =>
        {
            True(_window.SelectElementForTest("close-element"));
            True(_window.HighlightForTest.IsVisible);
            SystemCommands.CloseWindow(_window);
            PumpUntil(
                () => _window.ShutdownCompletionForTest.IsCompleted,
                TimeSpan.FromSeconds(5));
            True(_window.HighlightForTest.IsClosedForTest);
            False(_window.HealthTimerEnabledForTest);
            True(provider.Disposed);
            True(_ownedTarget is { HasExited: false });
        });
        Test("no dispatcher or health timer work remains after close", () =>
        {
            var reads = provider.HealthReadCount;
            PumpFor(TimeSpan.FromMilliseconds(1250));
            Equal(reads, provider.HealthReadCount);
            True(_window.ShutdownCompletionForTest.IsCompletedSuccessfully);
        });

        _window = null;
    }

    private void RunReleaseProcessAcceptance()
    {
        if (_ownedTarget is null || _ownedTarget.HasExited)
        {
            throw new InvalidOperationException(
                "The harness-owned target was not available for shutdown acceptance.");
        }

        var workerPidsBefore = WorkerPids();
        _ownedAgentView = StartProduct("AgentAccess.Overlay");
        var viewHandle = WaitForMainWindow(_ownedAgentView, WindowTimeout);
        Test("actual Release Agent View starts an isolated worker", () =>
        {
            True(viewHandle != 0);
            WaitUntil(
                () => WorkerPids().Except(workerPidsBefore).Any(),
                WindowTimeout);
        });

        HashSet<int> ownedWorkers = [];
        Test("normal UI Automation close is prompt", () =>
        {
            ownedWorkers = WorkerPids()
                .Except(workerPidsBefore)
                .ToHashSet();
            True(ownedWorkers.Count >= 1);
            var stopwatch = Stopwatch.StartNew();
            var root = AutomationElement.FromHandle(viewHandle)
                ?? throw new InvalidOperationException(
                    "Agent View UI Automation root was unavailable.");
            True(root.TryGetCurrentPattern(
                WindowPattern.Pattern,
                out var pattern));
            ((WindowPattern)pattern).Close();
            True(_ownedAgentView.WaitForExit(10_000));
            stopwatch.Stop();
            True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));
            Console.WriteLine(
                $"INFO Release Agent View UI close {stopwatch.Elapsed.TotalMilliseconds:F0} ms");
        });
        Test("worker exits while harness-owned target remains", () =>
        {
            WaitUntil(
                () => ownedWorkers.All(pid => !ProcessExists(pid)),
                TimeSpan.FromSeconds(10));
            True(_ownedTarget is { HasExited: false });
        });
        Test("synthetic target exits only when harness closes it", () =>
        {
            True(_ownedTarget.CloseMainWindow());
            True(_ownedTarget.WaitForExit(5000));
        });
        Test("no Agent View worker or SampleTarget process remains", () =>
        {
            False(Process.GetProcessesByName("AgentAccess.Overlay").Any());
            False(Process.GetProcessesByName("AgentAccess.Provider.Worker").Any());
            False(Process.GetProcessesByName("AgentAccess.SampleTarget").Any());
        });

        _ownedAgentView.Dispose();
        _ownedAgentView = null;
        _ownedTarget.Dispose();
        _ownedTarget = null;
    }

    private void Test(string name, Action action)
    {
        _total++;
        try
        {
            action();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            _failures.Add(name + ": " + ex.Message);
            Console.Error.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    private static void FocusJourney(
        IEnumerable<(string Name, Control Control)> journey)
    {
        foreach (var (name, control) in journey)
        {
            True(control.IsVisible, name + " is not visible.");
            True(control.IsEnabled, name + " is not enabled.");
            control.BringIntoView();
            PumpDispatcher();
            _ = control.Focus();
            _ = Keyboard.Focus(control);
            PumpDispatcher();
            True(
                control.IsKeyboardFocusWithin,
                name + " did not retain keyboard focus.");
        }
    }

    private static IReadOnlySet<string> AutomationNames(nint handle)
    {
        var root = AutomationElement.FromHandle(handle)
            ?? throw new InvalidOperationException(
                "Agent View UI Automation root was unavailable.");
        var elements = root.FindAll(
            TreeScope.Element | TreeScope.Descendants,
            System.Windows.Automation.Condition.TrueCondition);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (AutomationElement element in elements)
        {
            var name = element.Current.Name;
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static void HasChange(
        AgentViewSnapshotComparison comparison,
        string elementId,
        AgentViewSnapshotChangeKind kind,
        string field) =>
        True(comparison.Changes.Any(change =>
            change.ElementId == elementId
            && change.Kind == kind
            && change.Fields.Contains(field)));

    private static void HasField(
        AgentViewSnapshotComparison comparison,
        string elementId,
        string field) =>
        True(comparison.Changes.Any(change =>
            change.ElementId == elementId
            && change.Fields.Contains(field)));

    private static Process StartProduct(string projectName)
    {
        var executable = ProductExecutable(projectName);
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException(
                "Release executable was not built.",
                executable);
        }

        return Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        }) ?? throw new InvalidOperationException(
            "Failed to start " + projectName + ".");
    }

    private static string ProductExecutable(string projectName) =>
        Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            projectName,
            "bin",
            "Release",
            "net10.0-windows",
            projectName + ".exe"));

    private static nint WaitForMainWindow(
        Process process,
        TimeSpan timeout)
    {
        try
        {
            _ = process.WaitForInputIdle((int)timeout.TotalMilliseconds);
        }
        catch (InvalidOperationException)
        {
        }

        WaitUntil(() =>
        {
            process.Refresh();
            return !process.HasExited && process.MainWindowHandle != 0;
        }, timeout);
        return process.MainWindowHandle;
    }

    private static void WaitUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (stopwatch.Elapsed >= timeout)
            {
                throw new TimeoutException("A bounded acceptance wait expired.");
            }

            Thread.Sleep(25);
        }
    }

    private static void PumpUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (stopwatch.Elapsed >= timeout)
            {
                throw new TimeoutException("A bounded dispatcher wait expired.");
            }

            PumpDispatcher();
        }
    }

    private static void PumpFor(TimeSpan duration)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < duration)
        {
            PumpDispatcher();
        }
    }

    private static void PumpLayout(Window window)
    {
        window.UpdateLayout();
        PumpDispatcher();
        window.UpdateLayout();
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static HashSet<int> WorkerPids() =>
        Process.GetProcessesByName("AgentAccess.Provider.Worker")
            .Select(process =>
            {
                var id = process.Id;
                process.Dispose();
                return id;
            })
            .ToHashSet();

    private static bool ProcessExists(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void CloseOwnedWindow()
    {
        if (_window is null)
        {
            return;
        }

        try
        {
            _window.Close();
            PumpFor(TimeSpan.FromMilliseconds(100));
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _window = null;
        }
    }

    private static void CloseOwnedProcess(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                _ = process.CloseMainWindow();
                if (!process.WaitForExit(3000))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    private static (UiSnapshot A, UiSnapshot B) CreateComparisonSnapshots(
        int processId,
        nint handle,
        NativeBounds window)
    {
        var x = window.Left + 40;
        var y = window.Top + 80;
        var rootBounds = new UiBounds(
            window.Left,
            window.Top,
            window.Width,
            window.Height);
        var defaultBounds = new UiBounds(x, y, 180, 32);
        var rootA = Element(
            "root",
            null,
            "window",
            processId,
            handle,
            rootBounds,
            name: "Synthetic target",
            children:
            [
                "parent-a",
                "parent-b",
                "removed",
                "renamed",
                "value",
                "state",
                "relation",
                "pattern",
                "password",
                "unchanged"
            ]);
        var rootB = rootA with
        {
            Children =
            [
                "added",
                "parent-b",
                "parent-a",
                "renamed",
                "value",
                "state",
                "relation",
                "pattern",
                "password",
                "unchanged"
            ]
        };
        var a = new UiSnapshot(
            "snapshot-a",
            DateTimeOffset.UnixEpoch,
            new UiWindow(
                "root",
                "Synthetic private title",
                processId,
                "AgentAccess.SampleTarget",
                handle.ToInt64()),
            null,
            [
                rootA,
                Element("parent-a", "root", "pane", processId, handle, defaultBounds,
                    children: ["moved"]),
                Element("moved", "parent-a", "button", processId, handle, defaultBounds,
                    name: "Moved", automationId: "Moved", actions: [UiActionKind.Invoke]),
                Element("parent-b", "root", "pane", processId, handle, defaultBounds),
                Element("removed", "root", "button", processId, handle, defaultBounds,
                    name: "Removed", automationId: "Removed", actions: [UiActionKind.Invoke]),
                Element("renamed", "root", "button", processId, handle,
                    new UiBounds(x + 10, y + 10, 160, 28),
                    name: "Before", automationId: "Renamed", actions: [UiActionKind.Invoke]),
                Element("value", "root", "edit", processId, handle, defaultBounds,
                    name: "Value", value: "Before", automationId: "Value",
                    actions: [UiActionKind.SetValue]),
                Element("state", "root", "checkbox", processId, handle, defaultBounds,
                    name: "State", automationId: "State", actions: [UiActionKind.Toggle]),
                Element("relation", "root", "pane", processId, handle, defaultBounds,
                    name: "Relation", automationId: "Relation", children: ["rel-a", "rel-b"]),
                Element("rel-a", "relation", "text", processId, handle, defaultBounds,
                    name: "A", automationId: "RelA"),
                Element("rel-b", "relation", "text", processId, handle, defaultBounds,
                    name: "B", automationId: "RelB"),
                Element("pattern", "root", "button", processId, handle, defaultBounds,
                    name: "Pattern", automationId: "Pattern",
                    patterns: ["Invoke"], actions: [UiActionKind.Invoke]),
                Element("password", "root", "edit", processId, handle, defaultBounds,
                    name: "Password field", automationId: "Password", password: true),
                Element("unchanged", "root", "text", processId, handle, defaultBounds,
                    name: "Stable", automationId: "Stable")
            ],
            false,
            12,
            1200);
        var b = new UiSnapshot(
            "snapshot-b",
            DateTimeOffset.UnixEpoch.AddSeconds(1),
            a.Window,
            "state",
            [
                rootB,
                Element("added", "root", "button", processId, handle, defaultBounds,
                    name: "Added", automationId: "Added", actions: [UiActionKind.Invoke]),
                Element("parent-b", "root", "pane", processId, handle, defaultBounds,
                    children: ["moved"]),
                Element("moved", "parent-b", "button", processId, handle, defaultBounds,
                    name: "Moved", automationId: "Moved", actions: [UiActionKind.Invoke]),
                Element("parent-a", "root", "pane", processId, handle, defaultBounds),
                Element("renamed", "root", "button", processId, handle,
                    new UiBounds(x + 10, y + 10, 160, 28),
                    name: ComparisonName, automationId: "Renamed", actions: [UiActionKind.Invoke]),
                Element("value", "root", "edit", processId, handle, defaultBounds,
                    name: "Value", value: ComparisonValue, automationId: "Value",
                    actions: [UiActionKind.SetValue]),
                Element("state", "root", "checkbox", processId, handle, defaultBounds,
                    name: "State", automationId: "State", enabled: false, focused: true,
                    selected: true, toggleState: UiToggleState.On,
                    actions: [UiActionKind.Toggle]),
                Element("relation", "root", "pane", processId, handle, defaultBounds,
                    name: "Relation", automationId: "Relation", children: ["rel-b", "rel-a"]),
                Element("rel-b", "relation", "text", processId, handle, defaultBounds,
                    name: "B", automationId: "RelB"),
                Element("rel-a", "relation", "text", processId, handle, defaultBounds,
                    name: "A", automationId: "RelA"),
                Element("pattern", "root", "button", processId, handle, defaultBounds,
                    name: "Pattern", automationId: "Pattern",
                    patterns: ["Toggle"], actions: [UiActionKind.Toggle]),
                Element("password", "root", "edit", processId, handle, defaultBounds,
                    name: "Password field", automationId: "Password", password: true),
                Element("unchanged", "root", "text", processId, handle, defaultBounds,
                    name: "Stable", automationId: "Stable")
            ],
            false,
            12,
            1200);
        return (a, b);
    }

    private static string ComparisonName =>
        "Allowed Name " + new string('N', 600);

    private static string ComparisonValue =>
        "Allowed Value " + new string('V', 1100);

    private static UiSnapshot CreateSimpleSnapshot(
        string id,
        int processId,
        nint handle,
        NativeBounds window)
    {
        var root = Element(
            "root",
            null,
            "window",
            processId,
            handle,
            new UiBounds(window.Left, window.Top, window.Width, window.Height),
            name: "Synthetic target",
            children: ["close-element"]);
        var child = Element(
            "close-element",
            "root",
            "button",
            processId,
            handle,
            new UiBounds(window.Left + 30, window.Top + 60, 160, 30),
            name: "Close test",
            automationId: "CloseTest",
            actions: [UiActionKind.Invoke]);
        return new UiSnapshot(
            id,
            DateTimeOffset.UnixEpoch,
            new UiWindow(
                "root",
                "Synthetic private title",
                processId,
                "AgentAccess.SampleTarget",
                handle.ToInt64()),
            null,
            [root, child],
            false,
            12,
            1200);
    }

    private static UiSnapshot CreateLargeSnapshot(
        int processId,
        nint handle,
        NativeBounds window,
        int elementCount)
    {
        var childIds = Enumerable.Range(0, elementCount - 1)
            .Select(index => "node-" + index)
            .ToArray();
        var bounds = new UiBounds(
            window.Left + 10,
            window.Top + 40,
            100,
            24);
        var elements = new List<UiElement>(elementCount)
        {
            Element(
                "root",
                null,
                "window",
                processId,
                handle,
                new UiBounds(window.Left, window.Top, window.Width, window.Height),
                name: "Synthetic target",
                children: childIds)
        };
        elements.AddRange(childIds.Select((id, index) => Element(
            id,
            "root",
            "button",
            processId,
            handle,
            bounds,
            automationId: "Node" + index,
            actions: [UiActionKind.Invoke])));
        return new UiSnapshot(
            "snapshot-large",
            DateTimeOffset.UnixEpoch.AddSeconds(2),
            new UiWindow(
                "root",
                "Synthetic private title",
                processId,
                "AgentAccess.SampleTarget",
                handle.ToInt64()),
            null,
            elements,
            false,
            12,
            elementCount);
    }

    private static UiSnapshot ReplaceElement(
        UiSnapshot snapshot,
        string elementId,
        Func<UiElement, UiElement> replace,
        string snapshotId) =>
        snapshot with
        {
            Id = snapshotId,
            Elements = snapshot.Elements.Select(item =>
                item.Id == elementId ? replace(item) : item).ToArray()
        };

    private static ProviderSnapshotMetadata Metadata(
        UiSnapshot snapshot,
        long generation) =>
        new(
            snapshot.Id,
            generation,
            "registry",
            true,
            snapshot.Elements.Count,
            snapshot.Truncated,
            1,
            null,
            snapshot.CapturedAtUtc);

    private static ProviderHealthSnapshot Health(
        long generation,
        ProviderSupervisorState state) =>
        new(
            state,
            generation,
            1234,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            0,
            0,
            0,
            3,
            state == ProviderSupervisorState.Ready ? null : "GENERATION_LOST",
            "1.0",
            true);

    private static UiElement Element(
        string id,
        string? parentId,
        string role,
        int processId,
        nint handle,
        UiBounds bounds,
        string name = "",
        string? value = null,
        string automationId = "",
        bool password = false,
        bool enabled = true,
        bool focused = false,
        bool? selected = null,
        UiToggleState? toggleState = null,
        IReadOnlyList<string>? patterns = null,
        IReadOnlyList<UiActionKind>? actions = null,
        IReadOnlyList<string>? children = null) =>
        new(
            id,
            parentId,
            role,
            name,
            value,
            automationId,
            "SyntheticClass",
            "WPF",
            role,
            bounds,
            new UiElementState(
                enabled,
                false,
                focused,
                actions?.Count > 0,
                password,
                false,
                Selected: selected,
                ToggleState: toggleState),
            patterns ?? [],
            actions ?? [],
            children ?? [],
            parentId is null ? 0 : 1,
            processId,
            handle.ToInt64(),
            [],
            "fingerprint-" + id);

    private static void True(bool value, string? message = null)
    {
        if (!value)
        {
            throw new InvalidOperationException(message ?? "Expected true.");
        }
    }

    private static void False(bool value)
    {
        if (value)
        {
            throw new InvalidOperationException("Expected false.");
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', received '{actual}'.");
        }
    }

    private static void Near(double expected, double actual, double tolerance)
    {
        if (Math.Abs(expected - actual) > tolerance)
        {
            throw new InvalidOperationException(
                $"Expected '{expected}' +/- '{tolerance}', received '{actual}'.");
        }
    }
}

internal sealed class FakeProvider :
    IUiWindowSource,
    IProviderHealthSource,
    IProviderSnapshotMetadataSource,
    IAsyncDisposable
{
    private readonly int _processId;
    private readonly long _nativeWindowHandle;
    private readonly Dictionary<string, ProviderSnapshotMetadata> _metadata =
        new(StringComparer.Ordinal);
    private UiSnapshot _snapshot;
    private ProviderHealthSnapshot _health;
    private int _healthReadCount;

    public FakeProvider(
        int processId,
        nint nativeWindowHandle,
        UiSnapshot snapshot,
        long generation)
    {
        _processId = processId;
        _nativeWindowHandle = nativeWindowHandle.ToInt64();
        _snapshot = snapshot;
        _health = HeadedHealth(generation, ProviderSupervisorState.Ready);
        _metadata[snapshot.Id] = HeadedMetadata(snapshot, generation);
    }

    public IReadOnlyList<UiWindowCandidate> AdditionalWindows { get; set; } = [];
    public bool Disposed { get; private set; }
    public int HealthReadCount => Volatile.Read(ref _healthReadCount);
    public ProviderHealthSnapshot Health
    {
        get
        {
            _ = Interlocked.Increment(ref _healthReadCount);
            return _health;
        }
    }

    public void SetSnapshot(UiSnapshot snapshot, long generation)
    {
        _snapshot = snapshot;
        _metadata[snapshot.Id] = HeadedMetadata(snapshot, generation);
        SetHealth(generation, ProviderSupervisorState.Ready);
    }

    public void SetHealth(long generation, ProviderSupervisorState state) =>
        _health = HeadedHealth(generation, state);

    public ProviderSnapshotMetadata Metadata(string snapshotId) =>
        _metadata[snapshotId];

    public Task<IReadOnlyList<UiWindowCandidate>> ListWindowsAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UiWindowCandidate>>(
        [
            new UiWindowCandidate(
                _nativeWindowHandle,
                _processId,
                "AgentAccess.SampleTarget",
                "Synthetic target"),
            .. AdditionalWindows
        ]);

    public Task<UiSnapshot> CaptureWindowAsync(
        long nativeWindowHandle,
        CancellationToken cancellationToken = default)
    {
        if (nativeWindowHandle != _nativeWindowHandle)
        {
            throw new InvalidOperationException("Unexpected target handle.");
        }

        return Task.FromResult(_snapshot);
    }

    public Task<UiSnapshot> CaptureActiveWindowAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(_snapshot);

    public bool TryGetSnapshotMetadata(
        string snapshotId,
        out ProviderSnapshotMetadata? metadata)
    {
        var found = _metadata.TryGetValue(snapshotId, out var value);
        metadata = value;
        return found;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    private static ProviderSnapshotMetadata HeadedMetadata(
        UiSnapshot snapshot,
        long generation) =>
        new(
            snapshot.Id,
            generation,
            "registry",
            true,
            snapshot.Elements.Count,
            snapshot.Truncated,
            1,
            null,
            snapshot.CapturedAtUtc);

    private static ProviderHealthSnapshot HeadedHealth(
        long generation,
        ProviderSupervisorState state) =>
        new(
            state,
            generation,
            1234,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            0,
            0,
            0,
            3,
            state == ProviderSupervisorState.Ready ? null : "GENERATION_LOST",
            "1.0",
            true);
}

internal readonly record struct NativeBounds(
    int Left,
    int Top,
    int Width,
    int Height);

internal static class NativeMethods
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(nint windowHandle);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(
        nint windowHandle,
        out NativeRectangle rectangle);

    public static NativeBounds WindowBounds(nint windowHandle)
    {
        if (!GetWindowRect(windowHandle, out var rectangle))
        {
            throw new InvalidOperationException("Unable to read native window bounds.");
        }

        return new NativeBounds(
            rectangle.Left,
            rectangle.Top,
            rectangle.Right - rectangle.Left,
            rectangle.Bottom - rectangle.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
