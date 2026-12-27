using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AgentAccess.ApprovalDesk;
using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.ApprovalDesk.SelfTest;

internal static class Program
{
    [STAThread]
    public static int Main()
    {
        using var environment = new IsolatedApprovalEnvironment();
        var application = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };
        MainWindow? window = null;
        var transport = new RecordingApprovalHandler(environment);
        var confirmations = new List<(string ApprovalId, bool Approved)>();
        var closed = false;
        var failures = 0;
        var completed = 0;

        try
        {
            window = new MainWindow(
                enableAutomaticRefresh: false,
                messageHandler: transport,
                confirmDecision: (row, approved) =>
                {
                    confirmations.Add((row.ApprovalId, approved));
                    return true;
                })
            {
                Width = 780,
                Height = 480,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
                ShowInTaskbar = false
            };
            window.Approvals.Add(CreateSyntheticApproval());
            window.Closed += (_, _) => closed = true;
            window.Show();
            PumpDispatcher();
            window.UpdateLayout();
            PumpDispatcher();

            var tests = new (string Name, Action Run)[]
            {
                ("isolated credentials populate live controls without automatic network refresh", () =>
                    EnvironmentValuesPopulateControls(window, environment)),
                ("780x480 live layout keeps every required control visible and bounded", () =>
                    MinimumWindowLayoutIsUsable(window)),
                ("actual Approval Desk physical DPI matches WPF scale", () =>
                    ActualDpiMatchesWpf(window)),
                ("bounded SampleTarget approval context renders in the live grid", () =>
                    SyntheticApprovalContextRenders(window)),
                ("password control is identified and secret-free in rendered UI text", () =>
                    PasswordControlIsRedacted(window, environment)),
                ("keyboard tab traversal reaches every core interactive control", () =>
                    KeyboardTraversalReachesCoreControls(window)),
                ("non-loopback request creation fails before any network operation", () =>
                    NonLoopbackRequestIsRejected(window)),
                ("Approve handler sends one exact bounded loopback decision", () =>
                    DecisionHandlerSendsExactRequest(
                        window,
                        transport,
                        confirmations,
                        approved: true)),
                ("Deny handler sends one exact bounded loopback decision", () =>
                    DecisionHandlerSendsExactRequest(
                        window,
                        transport,
                        confirmations,
                        approved: false)),
                ("window closes promptly without persisting credentials", () =>
                    CloseIsPromptAndDoesNotPersist(window, environment, () => closed))
            };

            foreach (var (name, run) in tests)
            {
                try
                {
                    run();
                    completed++;
                    Console.WriteLine($"PASS  {name}");
                }
                catch (Exception ex)
                {
                    failures++;
                    Console.WriteLine($"FAIL  {name}: {ex.Message}");
                }
            }

            Console.WriteLine();
            Console.WriteLine(
                $"{completed}/{tests.Length} Approval Desk WPF self-tests passed.");
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine($"FAIL  Approval Desk WPF test initialization: {ex.Message}");
        }
        finally
        {
            if (window is not null && !closed)
            {
                window.Close();
            }

            application.Shutdown();
        }

        return failures == 0 ? 0 : 1;
    }

    private static void EnvironmentValuesPopulateControls(
        MainWindow window,
        IsolatedApprovalEnvironment environment)
    {
        Assert(Element<TextBox>(window, "UrlTextBox").Text
            == environment.SecureApiUrl);
        Assert(Element<TextBox>(window, "ClientIdTextBox").Text
            == environment.ClientId);
        Assert(Element<PasswordBox>(window, "SecretPasswordBox").Password
            == environment.Secret);
        Assert(Element<TextBlock>(window, "StatusTextBlock").Text.Contains(
            "not persisted",
            StringComparison.OrdinalIgnoreCase));

        var timer = typeof(MainWindow).GetField(
            "_timer",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(window) as DispatcherTimer;
        Assert(timer is not null && !timer.IsEnabled);
    }

    private static void MinimumWindowLayoutIsUsable(MainWindow window)
    {
        Assert(window.IsVisible);
        Assert(window.ActualWidth >= 780 && window.ActualWidth < 782);
        Assert(window.ActualHeight >= 480 && window.ActualHeight < 482);

        var required = new[]
        {
            "UrlTextBox",
            "ClientIdTextBox",
            "SecretPasswordBox",
            "RefreshButton",
            "ApprovalGrid",
            "NoteTextBox",
            "DenyButton",
            "ApproveButton",
            "StatusTextBlock"
        };
        foreach (var name in required)
        {
            AssertVisibleAndBounded(window, Element<FrameworkElement>(window, name));
        }
    }

    private static void SyntheticApprovalContextRenders(MainWindow window)
    {
        var grid = Element<DataGrid>(window, "ApprovalGrid");
        Assert(window.Approvals.Count == 1);
        var row = window.Approvals[0];
        Assert(grid.Items.Count == 1);
        Assert(row.ProcessName == "AgentAccess.SampleTarget");
        Assert(row.WindowTitle == "AgentAccess Sample Target");
        Assert(row.ElementName == "Synthetic toggle");
        Assert(row.Action == "Toggle");
        Assert(row.Risk == "Mutating");

        var expectedCells = new (int Index, string Text)[]
        {
            (3, "AgentAccess.SampleTarget"),
            (4, "AgentAccess Sample Target"),
            (5, "Synthetic toggle"),
            (6, "Toggle"),
            (7, "Mutating")
        };
        foreach (var (index, expected) in expectedCells)
        {
            grid.ScrollIntoView(row, grid.Columns[index]);
            grid.UpdateLayout();
            PumpDispatcher();
            var content = grid.Columns[index].GetCellContent(row);
            Assert(content is TextBlock text && text.Text == expected);
        }
    }

    private static void ActualDpiMatchesWpf(MainWindow window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        Assert(handle != 0);
        var dpi = NativeMethods.GetDpiForWindow(handle);
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        Assert(dpi >= 96);
        Assert(Math.Abs(scale - (dpi / 96d)) < 0.01);
        Console.WriteLine(
            $"INFO  Approval Desk DPI {dpi} ({scale * 100:F0}% actual system scale)");
    }

    private static void PasswordControlIsRedacted(
        MainWindow window,
        IsolatedApprovalEnvironment environment)
    {
        var password = Element<PasswordBox>(window, "SecretPasswordBox");
        var peer = UIElementAutomationPeer.CreatePeerForElement(password)
            ?? new PasswordBoxAutomationPeer(password);
        Assert(peer.IsPassword());
        Assert(peer.GetAutomationControlType() == AutomationControlType.Edit);
        Assert(peer.GetName() == "Approval client secret");

        var renderedStrings = VisualDescendants(window)
            .SelectMany(element => VisibleStrings(element))
            .ToArray();
        Assert(!renderedStrings.Any(value => value.Contains(
            environment.Secret,
            StringComparison.Ordinal)));
    }

    private static void KeyboardTraversalReachesCoreControls(MainWindow window)
    {
        var expected = new FrameworkElement[]
        {
            Element<TextBox>(window, "UrlTextBox"),
            Element<TextBox>(window, "ClientIdTextBox"),
            Element<PasswordBox>(window, "SecretPasswordBox"),
            Element<Button>(window, "RefreshButton"),
            Element<DataGrid>(window, "ApprovalGrid"),
            Element<TextBox>(window, "NoteTextBox"),
            Element<Button>(window, "DenyButton"),
            Element<Button>(window, "ApproveButton")
        };

        _ = window.Activate();
        Assert(expected[0].Focus());
        PumpDispatcher();
        var reached = new HashSet<FrameworkElement>(
            ReferenceEqualityComparer.Instance);
        for (var index = 0; index < 64 && reached.Count < expected.Length; index++)
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            foreach (var control in expected.Where(control =>
                IsSelfOrDescendant(focused, control)))
            {
                reached.Add(control);
            }

            if (focused is not UIElement element
                || !element.MoveFocus(new TraversalRequest(
                    FocusNavigationDirection.Next)))
            {
                break;
            }

            PumpDispatcher();
        }

        if (reached.Count != expected.Length)
        {
            var missing = expected
                .Where(control => !reached.Contains(control))
                .Select(control => control.Name);
            throw new InvalidOperationException(
                $"Tab traversal did not reach: {string.Join(", ", missing)}.");
        }
    }

    private static void NonLoopbackRequestIsRejected(MainWindow window)
    {
        var url = Element<TextBox>(window, "UrlTextBox");
        var original = url.Text;
        url.Text = "http://example.com:8766";
        try
        {
            var method = typeof(MainWindow).GetMethod(
                "CreateRequest",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException(
                    "CreateRequest was not found.");
            try
            {
                using var request = method.Invoke(
                    window,
                    new object[] { HttpMethod.Get, "/v1/authorization/approvals" })
                    as HttpRequestMessage;
            }
            catch (TargetInvocationException ex)
                when (ex.InnerException is InvalidOperationException inner
                    && inner.Message.Contains(
                        "loopback",
                        StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            throw new InvalidOperationException(
                "A non-loopback Secure API URL was accepted.");
        }
        finally
        {
            url.Text = original;
        }
    }

    private static void DecisionHandlerSendsExactRequest(
        MainWindow window,
        RecordingApprovalHandler transport,
        List<(string ApprovalId, bool Approved)> confirmations,
        bool approved)
    {
        var decisionNumber = transport.Decisions.Count + 1;
        var approvalId = approved
            ? "sample-approval-approve"
            : "sample-approval-deny";
        var note = approved
            ? "bounded approval note"
            : "bounded denial note";
        var row = CreateSyntheticApproval(approvalId);
        window.Approvals.Clear();
        window.Approvals.Add(row);
        var grid = Element<DataGrid>(window, "ApprovalGrid");
        grid.SelectedItem = row;
        Element<TextBox>(window, "NoteTextBox").Text = $" {note} ";
        window.UpdateLayout();
        PumpDispatcher();

        Element<Button>(
            window,
            approved ? "ApproveButton" : "DenyButton").RaiseEvent(
                new RoutedEventArgs(Button.ClickEvent));
        WaitUntil(
            () => transport.Decisions.Count == decisionNumber
                && transport.RefreshCount == decisionNumber
                && window.Approvals.Count == 0,
            "The approval decision and refresh did not complete.");

        var captured = transport.Decisions[^1];
        Assert(captured.ApprovalId == approvalId);
        Assert(captured.Approved == approved);
        Assert(captured.Note == note);
        Assert(captured.Uri.Scheme == Uri.UriSchemeHttp);
        Assert(captured.Uri.IsLoopback);
        Assert(captured.Uri.AbsolutePath
            == $"/v1/authorization/approvals/{approvalId}/decision");
        Assert(captured.ClientId == transport.ExpectedClientId);
        Assert(captured.Secret == transport.ExpectedSecret);
        Assert(!captured.Json.Contains(
            transport.ExpectedSecret,
            StringComparison.Ordinal));
        Assert(confirmations[^1] == (approvalId, approved));
        Assert(Element<TextBox>(window, "NoteTextBox").Text.Length == 0);
        Assert(Element<TextBlock>(window, "StatusTextBlock").Text.StartsWith(
            "0 pending approval(s).",
            StringComparison.Ordinal));
    }

    private static void CloseIsPromptAndDoesNotPersist(
        MainWindow window,
        IsolatedApprovalEnvironment environment,
        Func<bool> wasClosed)
    {
        var stopwatch = Stopwatch.StartNew();
        window.Close();
        PumpDispatcher();
        stopwatch.Stop();
        Assert(wasClosed());
        Assert(!window.IsVisible);
        Assert(stopwatch.Elapsed < TimeSpan.FromSeconds(2));
        Assert(Application.Current.Windows.Count == 0);
        environment.AssertNoPersistedCredentials();
    }

    private static T Element<T>(Window window, string name)
        where T : FrameworkElement =>
        window.FindName(name) as T
        ?? throw new InvalidOperationException(
            $"Required control '{name}' was not found.");

    private static void AssertVisibleAndBounded(
        Window window,
        FrameworkElement element)
    {
        Assert(element.Visibility == Visibility.Visible && element.IsVisible);
        Assert(element.ActualWidth > 0 && element.ActualHeight > 0);
        var bounds = element.TransformToAncestor(window).TransformBounds(
            new Rect(new Point(), element.RenderSize));
        const double tolerance = 0.5;
        Assert(bounds.Left >= -tolerance);
        Assert(bounds.Top >= -tolerance);
        Assert(bounds.Right <= window.ActualWidth + tolerance);
        Assert(bounds.Bottom <= window.ActualHeight + tolerance);
    }

    private static ApprovalRow CreateSyntheticApproval(
        string approvalId = "wpf-selftest-approval")
    {
        var now = DateTimeOffset.UtcNow;
        return new ApprovalRow(new AgentAccessApprovalRecord(
            approvalId,
            "synthetic-requester",
            AgentAccessCapability.ActionExecute,
            "bounded-synthetic-digest",
            new ApprovalDisplayTarget(
                "AgentAccess.SampleTarget",
                "AgentAccess Sample Target",
                "Synthetic toggle",
                "check box",
                "SyntheticToggle",
                UiActionKind.Toggle,
                UiActionRisk.Mutating),
            now,
            now.AddMinutes(5),
            ApprovalState.Pending));
    }

    private static IEnumerable<DependencyObject> VisualDescendants(
        DependencyObject root)
    {
        yield return root;
        for (var index = 0;
            index < VisualTreeHelper.GetChildrenCount(root);
            index++)
        {
            foreach (var descendant in VisualDescendants(
                VisualTreeHelper.GetChild(root, index)))
            {
                yield return descendant;
            }
        }
    }

    private static IEnumerable<string> VisibleStrings(
        DependencyObject element)
    {
        var automationName = System.Windows.Automation.AutomationProperties
            .GetName(element);
        if (!string.IsNullOrEmpty(automationName))
        {
            yield return automationName;
        }

        if (element is TextBlock textBlock)
        {
            yield return textBlock.Text;
        }
        else if (element is TextBox textBox)
        {
            yield return textBox.Text;
        }
        else if (element is ContentControl { Content: string content })
        {
            yield return content;
        }

        yield return element.ToString() ?? string.Empty;
    }

    private static bool IsSelfOrDescendant(
        DependencyObject? candidate,
        DependencyObject ancestor)
    {
        while (candidate is not null)
        {
            if (ReferenceEquals(candidate, ancestor))
            {
                return true;
            }

            candidate = candidate is Visual
                ? VisualTreeHelper.GetParent(candidate)
                : LogicalTreeHelper.GetParent(candidate);
        }

        return false;
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void WaitUntil(Func<bool> condition, string failure)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
        {
            PumpDispatcher();
        }

        if (!condition())
        {
            throw new TimeoutException(failure);
        }
    }

    private static void Assert(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Assertion failed.");
        }
    }

    private sealed class IsolatedApprovalEnvironment : IDisposable
    {
        private static readonly string[] Names =
        {
            "AGENTACCESS_SECURE_URL",
            "AGENTACCESS_APPROVER_CLIENT_ID",
            "AGENTACCESS_APPROVER_SECRET",
            "AGENTACCESS_AUTHORIZATION_STORE",
            "AGENTACCESS_AUDIT_PATH"
        };

        private readonly Dictionary<string, string?> _original =
            Names.ToDictionary(
                name => name,
                Environment.GetEnvironmentVariable,
                StringComparer.Ordinal);

        public IsolatedApprovalEnvironment()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                $"agentaccess-approvaldesk-selftest-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            SecureApiUrl = "http://127.0.0.1:1";
            ClientId = $"wpf-selftest-{Guid.NewGuid():N}";
            Secret = $"synthetic-{Guid.NewGuid():N}";
            Environment.SetEnvironmentVariable(
                "AGENTACCESS_SECURE_URL",
                SecureApiUrl);
            Environment.SetEnvironmentVariable(
                "AGENTACCESS_APPROVER_CLIENT_ID",
                ClientId);
            Environment.SetEnvironmentVariable(
                "AGENTACCESS_APPROVER_SECRET",
                Secret);
            Environment.SetEnvironmentVariable(
                "AGENTACCESS_AUTHORIZATION_STORE",
                Path.Combine(Root, "authorization.json"));
            Environment.SetEnvironmentVariable(
                "AGENTACCESS_AUDIT_PATH",
                Path.Combine(Root, "audit.jsonl"));
        }

        public string Root { get; }
        public string SecureApiUrl { get; }
        public string ClientId { get; }
        public string Secret { get; }

        public void AssertNoPersistedCredentials()
        {
            var files = Directory.EnumerateFiles(
                Root,
                "*",
                SearchOption.AllDirectories).ToArray();
            Assert(files.Length == 0);
        }

        public void Dispose()
        {
            foreach (var (name, value) in _original)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class RecordingApprovalHandler : HttpMessageHandler
    {
        public RecordingApprovalHandler(IsolatedApprovalEnvironment environment)
        {
            ExpectedClientId = environment.ClientId;
            ExpectedSecret = environment.Secret;
        }

        public string ExpectedClientId { get; }
        public string ExpectedSecret { get; }
        public List<CapturedDecision> Decisions { get; } = new();
        public int RefreshCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri
                ?? throw new InvalidOperationException("Request URI was absent.");
            if (!uri.IsLoopback)
            {
                throw new InvalidOperationException(
                    "The Approval Desk attempted a non-loopback request.");
            }

            var clientId = SingleHeader(
                request,
                "X-AgentAccess-Client-Id");
            var secret = SingleHeader(
                request,
                "X-AgentAccess-Client-Secret");
            if (clientId != ExpectedClientId || secret != ExpectedSecret)
            {
                throw new InvalidOperationException(
                    "The Approval Desk sent incorrect credentials.");
            }

            if (request.Method == HttpMethod.Get
                && uri.AbsolutePath == "/v1/authorization/approvals")
            {
                RefreshCount++;
                return JsonResponse("[]");
            }

            if (request.Method == HttpMethod.Post
                && uri.AbsolutePath.StartsWith(
                    "/v1/authorization/approvals/",
                    StringComparison.Ordinal)
                && uri.AbsolutePath.EndsWith(
                    "/decision",
                    StringComparison.Ordinal))
            {
                var json = await (request.Content
                    ?? throw new InvalidOperationException(
                        "Decision body was absent."))
                    .ReadAsStringAsync(cancellationToken);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                var segments = uri.AbsolutePath.Split(
                    '/',
                    StringSplitOptions.RemoveEmptyEntries);
                Decisions.Add(new CapturedDecision(
                    Uri.UnescapeDataString(segments[3]),
                    root.GetProperty("approved").GetBoolean(),
                    root.TryGetProperty("note", out var note)
                        ? note.GetString()
                        : null,
                    uri,
                    clientId,
                    secret,
                    json));
                return JsonResponse("{}");
            }

            throw new InvalidOperationException(
                $"Unexpected Approval Desk request: {request.Method} {uri.AbsolutePath}");
        }

        private static string SingleHeader(
            HttpRequestMessage request,
            string name) =>
            request.Headers.TryGetValues(name, out var values)
                ? values.Single()
                : throw new InvalidOperationException(
                    $"Required header '{name}' was absent.");

        private static HttpResponseMessage JsonResponse(string json) => new(
            HttpStatusCode.OK)
        {
            Content = new StringContent(
                json,
                Encoding.UTF8,
                "application/json")
        };
    }

    private sealed record CapturedDecision(
        string ApprovalId,
        bool Approved,
        string? Note,
        Uri Uri,
        string ClientId,
        string Secret,
        string Json);

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(nint windowHandle);
    }
}
