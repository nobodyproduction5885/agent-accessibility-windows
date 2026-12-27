using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AgentAccess.ControlCenter;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;
using AgentAccess.Installation.Windows;
using AgentAccess.Onboarding;

var root = FindRepositoryRoot();
var tests = new (string Name, Action Run)[]
{
    ("command catalog exact", CommandCatalogExact),
    ("destructive commands confirmed", DestructiveCommandsConfirmed),
    ("safe commands unconfirmed", SafeCommandsUnconfirmed),
    ("catalog has no generic execution", CatalogHasNoGenericExecution),
    ("window minimum size", WindowMinimumSize),
    ("buttons have automation names", ButtonsHaveAutomationNames),
    ("output is read only", OutputIsReadOnly),
    ("no secret input surface", NoSecretInputSurface),
    ("bounded output rendering", BoundedOutputRendering),
    ("role launcher allowlist", RoleLauncherAllowlist),
    ("maintenance uses verified Setup launcher", MaintenanceUsesVerifiedSetupLauncher),
    ("no test target references", NoTestTargetReferences),
    ("enrollment writes credential vault", EnrollmentWritesCredentialVault),
    ("mcp configuration omits secret", McpConfigurationOmitsSecret),
    ("fixed installation operations", FixedInstallationOperations),
    ("isolated installation roots are paired and exact", IsolatedInstallationRootsArePairedAndExact),
    ("installed health rejects manifest and entry-point version drift", InstalledHealthRejectsVersionDrift),
    ("single installed client persists across coordinators", SingleInstalledClientPersistsAcrossCoordinators),
    ("duplicate enrollment rejects without state mutation", DuplicateEnrollmentRejectsWithoutStateMutation),
    ("missing and mismatched client state is not enrolled", MissingAndMismatchedClientStateIsNotEnrolled),
    ("multiple persisted clients fail closed", MultiplePersistedClientsFailClosed),
    ("headed Control Center accessibility and shutdown", HeadedControlCenterAccessibilityAndShutdown)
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

Console.WriteLine(
    $"Control Center self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
if (failures.Count != 0)
{
    throw new InvalidOperationException(
        "Control Center self-tests failed: " + string.Join(" | ", failures));
}

void CommandCatalogExact()
{
    var expected = new[]
    {
        ControlCenterCommand.RefreshHealth,
        ControlCenterCommand.StartRuntime,
        ControlCenterCommand.StopRuntime,
        ControlCenterCommand.RestartRuntime,
        ControlCenterCommand.OpenAgentView,
        ControlCenterCommand.OpenApprovalDesk,
        ControlCenterCommand.EnrollClient,
        ControlCenterCommand.RotateClientSecret,
        ControlCenterCommand.RevokeClient,
        ControlCenterCommand.CopyMcpConfiguration,
        ControlCenterCommand.VerifyInstallation,
        ControlCenterCommand.RepairInstallation,
        ControlCenterCommand.StageLocalUpdate,
        ControlCenterCommand.Rollback,
        ControlCenterCommand.Uninstall,
        ControlCenterCommand.ExportDiagnostics
    };
    Equal(expected.Select(value => value.ToString()),
        ControlCenterCommandCatalog.All.Select(value => value.Command.ToString()));
}

void DestructiveCommandsConfirmed()
{
    foreach (var command in new[]
    {
        ControlCenterCommand.StopRuntime,
        ControlCenterCommand.RestartRuntime,
        ControlCenterCommand.EnrollClient,
        ControlCenterCommand.RotateClientSecret,
        ControlCenterCommand.RevokeClient,
        ControlCenterCommand.RepairInstallation,
        ControlCenterCommand.StageLocalUpdate,
        ControlCenterCommand.Rollback,
        ControlCenterCommand.Uninstall
    })
    {
        True(
            ControlCenterCommandCatalog.Get(command).RequiresConfirmation,
            $"{command} must require confirmation.");
    }
}

void SafeCommandsUnconfirmed()
{
    foreach (var command in new[]
    {
        ControlCenterCommand.RefreshHealth,
        ControlCenterCommand.StartRuntime,
        ControlCenterCommand.OpenAgentView,
        ControlCenterCommand.OpenApprovalDesk,
        ControlCenterCommand.CopyMcpConfiguration,
        ControlCenterCommand.VerifyInstallation,
        ControlCenterCommand.ExportDiagnostics
    })
    {
        False(
            ControlCenterCommandCatalog.Get(command).RequiresConfirmation,
            $"{command} should not require destructive confirmation.");
    }
}

void CatalogHasNoGenericExecution()
{
    var text = string.Join('|', ControlCenterCommandCatalog.All.Select(x => x.Command));
    NoMatch(text, "shell|command|process|script|registry|filesystem|browser|remote|network");
}

void WindowMinimumSize()
{
    var xaml = Source("src/AgentAccess.ControlCenter/MainWindow.xaml");
    Match(xaml, "MinWidth=\"980\"");
    Match(xaml, "MinHeight=\"640\"");
}

void ButtonsHaveAutomationNames()
{
    var xaml = Source("src/AgentAccess.ControlCenter/MainWindow.xaml");
    var buttons = Regex.Matches(xaml, "<Button\\b[^>]*>", RegexOptions.Singleline);
    True(buttons.Count >= 16, "Expected the fixed operational buttons.");
    foreach (Match button in buttons)
    {
        Match(button.Value, "AutomationProperties.Name=");
    }
}

void OutputIsReadOnly()
{
    var xaml = Source("src/AgentAccess.ControlCenter/MainWindow.xaml");
    Match(xaml, "<TextBlock x:Name=\"StatusText\"");
    Match(xaml, "x:Name=\"McpConfiguration\"[^>]+IsReadOnly=\"True\"");
}

void NoSecretInputSurface()
{
    var xaml = Source("src/AgentAccess.ControlCenter/MainWindow.xaml");
    NoMatch(xaml, "<PasswordBox");
    foreach (Match textBox in Regex.Matches(
        xaml,
        "<TextBox\\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline))
    {
        if (Regex.IsMatch(
            textBox.Value,
            "password|secret|private.?key",
            RegexOptions.IgnoreCase))
        {
            Match(textBox.Value, "IsReadOnly=\"True\"");
        }
    }
}

void BoundedOutputRendering()
{
    var source = Source("src/AgentAccess.ControlCenter/MainWindow.xaml.cs");
    Match(source, "BoundedError");
    Match(source, "code.Length <= 96");
    NoMatch(source, "StatusText.Text = exception.Message");
}

void RoleLauncherAllowlist()
{
    var source = Source("src/AgentAccess.Installation.Windows/WindowsRoleLauncher.cs");
    Match(source, "PackageFileRole.AgentView");
    Match(source, "PackageFileRole.ApprovalDesk");
    Match(source, "PackageFileRole.SecureHost");
    Match(source, "PackageFileRole.AdminCli");
    Match(source, "AllowedRoles");
    Match(source, "FileName = path");
    NoMatch(source, "cmd.exe|powershell.exe|pwsh.exe|UseShellExecute = true");
}

void MaintenanceUsesVerifiedSetupLauncher()
{
    foreach (var command in new[]
    {
        ControlCenterCommand.RepairInstallation,
        ControlCenterCommand.StageLocalUpdate,
        ControlCenterCommand.Uninstall
    })
    {
        True(
            ControlCenterCommandCatalog.Get(command).RequiresBundle,
            $"{command} must require a local signed bundle.");
    }
    var launcher = Source(
        "src/AgentAccess.Installation.Windows/WindowsRoleLauncher.cs");
    Match(launcher, "LaunchSetupAsync");
    Match(launcher, "PackageFileRole.Setup");
    Match(launcher, "VerifyExternalBundleAsync");
    Match(launcher, "EnsureMatchesActivePackage");
    Match(launcher, "INSTALLATION_MAINTENANCE_EXTERNAL_BUNDLE_REQUIRED");
    var coordinator = Source(
        "src/AgentAccess.ControlCenter/ControlCenterCoordinator.cs");
    Match(coordinator, "_launcher.LaunchSetupAsync");
    NoMatch(
        coordinator,
        "_engine\\.(?:RepairAsync|UpdateAsync|RollbackAsync|UninstallAsync)");
}

void NoTestTargetReferences()
{
    var files = Directory.GetFiles(
        Path.Combine(root, "src", "AgentAccess.ControlCenter"),
        "*",
        SearchOption.AllDirectories)
        .Where(path => Path.GetExtension(path) is ".cs" or ".xaml" or ".csproj");
    var text = string.Join('\n', files.Select(File.ReadAllText));
    NoMatch(text, "ProjectReference[^>]+(?:SampleTarget|SelfTest|FaultTarget)|FaultTarget");
    var adapter = Source("src/AgentAccess.ControlCenter/ControlCenterEnrollmentAuthorityAdapter.cs");
    Match(adapter, "AgentAccess.SampleTarget");
    Match(adapter, "SampleTarget-only profile");
}

void EnrollmentWritesCredentialVault()
{
    var source = Source("src/AgentAccess.Onboarding/OnboardingService.cs");
    Match(source, "ICredentialVault");
    Match(source, "WriteAsync");
    Match(source, "CryptographicOperations.ZeroMemory");
    var adapter = Source("src/AgentAccess.ControlCenter/ControlCenterEnrollmentAuthorityAdapter.cs");
    Match(adapter, "IAgentAccessEnrollmentAuthority");
}

void McpConfigurationOmitsSecret()
{
    var source = Source("src/AgentAccess.Installation/McpInstalledConfigurationBuilder.cs");
    NoMatch(source, "CLIENT_SECRET|ClientSecret");
    Match(source, "credentialTarget");
}

void FixedInstallationOperations()
{
    Equal(
        new[] { "Install", "Verify", "Repair", "Update", "Rollback", "Uninstall", "PurgeUserData" },
        Enum.GetValues<SetupOperation>().Select(value => value.ToString()));
}

void IsolatedInstallationRootsArePairedAndExact()
{
    var previousProduct = Environment.GetEnvironmentVariable(
        WindowsInstallationRoots.ProductRootEnvironmentVariable);
    var previousState = Environment.GetEnvironmentVariable(
        WindowsInstallationRoots.StateRootEnvironmentVariable);
    var acceptanceRoot = Path.Combine(
        Path.GetTempPath(),
        "AgentAccess-roots-" + Guid.NewGuid().ToString("N"));
    var product = Path.Combine(acceptanceRoot, "product");
    var state = Path.Combine(acceptanceRoot, "state");
    try
    {
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.ProductRootEnvironmentVariable,
            product);
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.StateRootEnvironmentVariable,
            state);
        var layout = WindowsInstallationRoots.CurrentUser();
        True(
            string.Equals(layout.ProductRoot, Path.GetFullPath(product), StringComparison.OrdinalIgnoreCase),
            "The isolated product root must be exact.");
        True(
            string.Equals(layout.StateRoot, Path.GetFullPath(state), StringComparison.OrdinalIgnoreCase),
            "The isolated state root must be exact.");
        True(
            string.Equals(
                WindowsInstallationRoots.CurrentUserStartMenuRoot(),
                Path.GetFullPath(Path.Combine(state, "start-menu")),
                StringComparison.OrdinalIgnoreCase),
            "The isolated Start Menu root must remain inside isolated state.");

        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.StateRootEnvironmentVariable,
            null);
        try
        {
            _ = WindowsInstallationRoots.CurrentUser();
            throw new InvalidOperationException(
                "A partial isolated-root override must fail closed.");
        }
        catch (InstallationContractException ex)
            when (ex.ErrorCode == "INSTALLATION_ROOT_OVERRIDE_INCOMPLETE")
        {
        }
    }
    finally
    {
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.ProductRootEnvironmentVariable,
            previousProduct);
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.StateRootEnvironmentVariable,
            previousState);
    }
}

void InstalledHealthRejectsVersionDrift()
{
    var temporary = Path.Combine(
        Path.GetTempPath(),
        "AgentAccess-health-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temporary);
    try
    {
        var source = typeof(WindowsInstallHealthProbe).Assembly.Location;
        var informationalVersion = FileVersionInfo.GetVersionInfo(source)
            .ProductVersion
            ?? throw new InvalidOperationException(
                "The test assembly has no product version.");
        var releaseVersion = informationalVersion.Split('+', 2)[0];
        var entryRoles = Enum.GetValues<PackageFileRole>()
            .Where(role => role is >= PackageFileRole.Bootstrap
                and <= PackageFileRole.ControlCenter)
            .ToArray();
        var files = new List<ReleaseManifestFile>();
        var entries = new List<ReleaseEntryPoint>();
        for (var index = 0; index < entryRoles.Length; index++)
        {
            var relative = $"payload/{index:D2}-{entryRoles[index]}.dll";
            var destination = Path.Combine(
                temporary,
                relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
            files.Add(new ReleaseManifestFile(
                relative,
                entryRoles[index],
                new FileInfo(destination).Length,
                new string('0', 64),
                AuthenticodeRequired: true));
            entries.Add(new ReleaseEntryPoint(
                entryRoles[index],
                relative,
                []));
        }
        var sbomPath = "sbom.spdx.json";
        File.WriteAllText(Path.Combine(temporary, sbomPath), "{}");
        files.Add(new ReleaseManifestFile(
            sbomPath,
            PackageFileRole.Sbom,
            2,
            new string('0', 64)));
        var manifest = new ReleaseManifest(
            AgentAccessInstallationVersion.ManifestSchema,
            AgentAccessInstallationVersion.ProductId,
            releaseVersion,
            "health-probe-test",
            PackageArchitecture.X64,
            "health-probe-test",
            DateTimeOffset.UtcNow,
            "0.5.0",
            1,
            1,
            sbomPath,
            new string('0', 64),
            files,
            entries);
        var probe = new WindowsInstallHealthProbe();
        var healthy = probe.ProbeAsync(temporary, manifest)
            .GetAwaiter().GetResult();
        True(healthy.Healthy, "Matching entry-point versions must be healthy.");

        var drifted = probe.ProbeAsync(
            temporary,
            manifest with { ProductVersion = releaseVersion + ".1" })
            .GetAwaiter().GetResult();
        False(drifted.Healthy, "A manifest version drift must fail health.");
        True(
            drifted.Code == "INSTALLATION_HEALTH_VERSION_MISMATCH",
            "Version drift must return the stable mismatch code.");
    }
    finally
    {
        Directory.Delete(temporary, recursive: true);
    }
}

void SingleInstalledClientPersistsAcrossCoordinators()
{
    WithIsolatedControlCenterState((_, state) =>
    {
        var descriptor = WriteClientState(state, "persisted_client");
        var first = new ControlCenterCoordinator();
        var firstDescriptor = first.GetInstalledClient();
        True(firstDescriptor == descriptor, "The first coordinator did not restore the installed client.");
        var firstConfiguration = first.CreateMcpConfigurationAsync(descriptor.Target)
            .GetAwaiter().GetResult();

        var restarted = new ControlCenterCoordinator();
        var restartedDescriptor = restarted.GetInstalledClient();
        True(restartedDescriptor == descriptor, "The restarted coordinator did not restore the same installed client.");
        var restartedConfiguration = restarted.CreateMcpConfigurationAsync(descriptor.Target)
            .GetAwaiter().GetResult();
        True(
            string.Equals(firstConfiguration, restartedConfiguration, StringComparison.Ordinal),
            "The restarted coordinator did not restore the same MCP configuration.");
        NoMatch(
            restartedConfiguration,
            "clientSecret|password|plaintext|Bearer\\s+");
    });
}

void DuplicateEnrollmentRejectsWithoutStateMutation()
{
    WithIsolatedControlCenterState((_, state) =>
    {
        WriteClientState(state, "existing_client");
        var before = StateDigest(state);
        var coordinator = new ControlCenterCoordinator();
        ExpectContract(
            "CONTROL_CENTER_CLIENT_ALREADY_ENROLLED",
            () => coordinator.EnrollAsync("Duplicate client", confirmed: true)
                .GetAwaiter().GetResult());
        var after = StateDigest(state);
        True(
            string.Equals(before, after, StringComparison.Ordinal),
            "Rejected duplicate enrollment changed persisted state.");
    });
}

void MissingAndMismatchedClientStateIsNotEnrolled()
{
    WithIsolatedControlCenterState((_, state) =>
    {
        var coordinator = new ControlCenterCoordinator();
        ExpectContract(
            "CONTROL_CENTER_CLIENT_NOT_ENROLLED",
            () => coordinator.CreateMcpConfigurationAsync("missing_client")
                .GetAwaiter().GetResult());

        var store = new CredentialDescriptorStore(
            Path.Combine(state, "configuration", "installed-clients.json"));
        store.Upsert(Descriptor("target_client", "different_client"));
        ExpectContract(
            "CONTROL_CENTER_CLIENT_NOT_ENROLLED",
            () => new ControlCenterCoordinator().GetInstalledClient());

        store.Remove("target_client");
        store.Upsert(Descriptor("missing_configuration", "missing_configuration"));
        ExpectContract(
            "CONTROL_CENTER_CLIENT_NOT_ENROLLED",
            () => new ControlCenterCoordinator()
                .CreateMcpConfigurationAsync("missing_configuration")
                .GetAwaiter().GetResult());

        store.Remove("missing_configuration");
        store.Upsert(Descriptor("configured_client", "configured_client"));
        var configurations = new AgentAccessInstalledMcpConfigurationStore(state);
        var mismatched = Configuration("different_configuration_client");
        var mismatchedPath = configurations.WriteAsync(mismatched)
            .GetAwaiter().GetResult();
        var expectedPath = configurations.GetPath("configured_client");
        Directory.CreateDirectory(Path.GetDirectoryName(expectedPath)!);
        File.Copy(mismatchedPath, expectedPath);
        ExpectContract(
            "CONTROL_CENTER_CLIENT_NOT_ENROLLED",
            () => new ControlCenterCoordinator()
                .CreateMcpConfigurationAsync("configured_client")
                .GetAwaiter().GetResult());
    });
}

void MultiplePersistedClientsFailClosed()
{
    WithIsolatedControlCenterState((_, state) =>
    {
        var store = new CredentialDescriptorStore(
            Path.Combine(state, "configuration", "installed-clients.json"));
        store.Upsert(Descriptor("first_client", "first_client"));
        store.Upsert(Descriptor("second_client", "second_client"));
        ExpectContract(
            "CONTROL_CENTER_CLIENT_STATE_INVALID",
            () => new ControlCenterCoordinator().GetInstalledClient());
    });
}

void HeadedControlCenterAccessibilityAndShutdown()
{
    WithIsolatedControlCenterState((_, _) =>
    {
        var completion = new TaskCompletionSource<Exception?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                RunHeadedControlCenterAssertions();
                completion.TrySetResult(null);
            }
            catch (Exception ex)
            {
                completion.TrySetResult(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var exception = completion.Task.WaitAsync(TimeSpan.FromSeconds(30))
            .GetAwaiter().GetResult();
        thread.Join(TimeSpan.FromSeconds(5));
        if (exception is not null)
        {
            throw new InvalidOperationException(
                "Headed Control Center acceptance failed: " + exception.Message,
                exception);
        }
    });
}

static void RunHeadedControlCenterAssertions()
{
    var passed = 0;
    var total = 0;
    MainWindow? window = null;
    try
    {
        window = new MainWindow(
            new ControlCenterCoordinator(),
            runStartupRefresh: false);
        window.Show();
        window.Activate();
        PumpDispatcher();
        var handle = new WindowInteropHelper(window).Handle;

        HeadedCheck("actual Control Center HWND and UIA identity", () =>
        {
            True(handle != 0, "The headed Control Center has no HWND.");
            True(ControlCenterNativeMethods.IsWindow(handle), "The headed Control Center HWND is invalid.");
            var automation = AutomationElement.FromHandle(handle)
                ?? throw new InvalidOperationException(
                    "The Control Center UI Automation root is unavailable.");
            True(
                automation.Current.Name == "AgentAccess Control Center",
                "The Control Center UI Automation name is incorrect.");
            True(
                automation.Current.ProcessId == Environment.ProcessId,
                "The Control Center UI Automation process identity is incorrect.");
        }, ref passed, ref total);

        HeadedCheck("actual physical DPI and minimum scroll layout", () =>
        {
            var dpi = ControlCenterNativeMethods.GetDpiForWindow(handle);
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            True(dpi >= 96, "The actual Control Center DPI is invalid.");
            True(
                Math.Abs(dpi / 96d - scale) <= 0.03,
                "The WPF and Win32 DPI values differ.");
            Console.WriteLine(
                $"INFO Control Center DPI {dpi} ({scale * 100:F0}% actual system scale)");
            True(window.MinWidth == 980d, "Control Center MinWidth changed.");
            True(window.MinHeight == 640d, "Control Center MinHeight changed.");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            PumpLayout(window);
            var scroller = VisualDescendants<ScrollViewer>(window)
                .OrderByDescending(value => value.ActualWidth * value.ActualHeight)
                .First();
            True(scroller.ViewportHeight > 0, "Minimum layout has no usable viewport.");
            True(
                VisualDescendants<Button>(window)
                    .All(button => button.ActualWidth > 0 && button.ActualHeight > 0),
                "Minimum layout collapsed a fixed operation.");
            var minimumHeight = window.MinHeight;
            window.MinHeight = 320;
            window.Height = 320;
            PumpLayout(window);
            True(scroller.ScrollableHeight > 0, "Constrained layout does not expose vertical scrolling.");
            scroller.ScrollToEnd();
            PumpDispatcher();
            True(scroller.VerticalOffset > 0, "Minimum layout scrolling did not move.");
            scroller.ScrollToHome();
            window.MinHeight = minimumHeight;
            window.Height = minimumHeight;
            PumpLayout(window);
        }, ref passed, ref total);

        HeadedCheck("fixed controls have accessible names", () =>
        {
            var buttons = VisualDescendants<Button>(window).ToArray();
            True(buttons.Length == 17, "The fixed Control Center button inventory changed.");
            var controls = VisualDescendants<Control>(window)
                .Where(control => control.Focusable
                    && !string.IsNullOrWhiteSpace(
                        System.Windows.Automation.AutomationProperties.GetName(control)))
                .ToArray();
            True(controls.Length == 22, "The fixed focusable control inventory changed.");
            foreach (var control in controls)
            {
                True(
                    !string.IsNullOrWhiteSpace(
                        System.Windows.Automation.AutomationProperties.GetName(control)),
                    $"A fixed {control.GetType().Name} has no accessible name.");
            }
            True(
                !VisualDescendants<PasswordBox>(window).Any(),
                "Control Center exposed a secret-input surface.");
        }, ref passed, ref total);

        HeadedCheck("keyboard traversal and visible focus", () =>
        {
            var controls = VisualDescendants<Control>(window)
                .Where(control => control.Focusable
                    && control.IsEnabled
                    && !string.IsNullOrWhiteSpace(
                        System.Windows.Automation.AutomationProperties.GetName(control)))
                .ToArray();
            var visited = new HashSet<Control>();
            controls[0].BringIntoView();
            True(controls[0].Focus(), "The first fixed control did not accept focus.");
            _ = Keyboard.Focus(controls[0]);
            PumpDispatcher();
            for (var index = 0; index < controls.Length * 3; index++)
            {
                if (Keyboard.FocusedElement is Control focused)
                {
                    visited.Add(focused);
                }
                if (Keyboard.FocusedElement is UIElement element)
                {
                    _ = element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                }
                PumpDispatcher();
            }
            True(
                controls.All(visited.Contains),
                "Keyboard traversal did not reach every fixed control.");
            foreach (var control in controls)
            {
                control.BringIntoView();
                _ = control.Focus();
                _ = Keyboard.Focus(control);
                PumpDispatcher();
                True(
                    control.IsKeyboardFocusWithin,
                    "A fixed control did not retain visible keyboard focus.");
            }
        }, ref passed, ref total);

        HeadedCheck("client display clears and normal shutdown is prompt", () =>
        {
            window.ApplyInstalledClient(Descriptor("headed_client", "headed_client"));
            window.McpConfiguration.Text = "secret-free configuration";
            True(window.ClientId.Text == "headed_client", "Client ID was not displayed.");
            True(window.CredentialTarget.Text == "headed_client", "Credential target was not displayed.");
            window.ApplyInstalledClient(descriptor: null);
            True(window.ClientId.Text.Length == 0, "Client ID was not cleared.");
            True(window.CredentialTarget.Text.Length == 0, "Credential target was not cleared.");
            True(window.McpConfiguration.Text.Length == 0, "MCP configuration was not cleared.");
            var stopwatch = Stopwatch.StartNew();
            window.Close();
            PumpDispatcher();
            stopwatch.Stop();
            True(
                !ControlCenterNativeMethods.IsWindow(handle),
                "The Control Center window remained after normal shutdown.");
            True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                "Normal Control Center shutdown exceeded five seconds.");
            window = null;
        }, ref passed, ref total);
    }
    finally
    {
        window?.Close();
        PumpDispatcher();
    }

    Console.WriteLine($"Headed Control Center acceptance: {passed}/{total} passed");
}

static void HeadedCheck(
    string name,
    Action action,
    ref int passed,
    ref int total)
{
    total++;
    action();
    passed++;
    Console.WriteLine("PASS headed " + name);
}

static IEnumerable<T> VisualDescendants<T>(DependencyObject parent)
    where T : DependencyObject
{
    for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
    {
        var child = VisualTreeHelper.GetChild(parent, index);
        if (child is T match)
        {
            yield return match;
        }
        foreach (var descendant in VisualDescendants<T>(child))
        {
            yield return descendant;
        }
    }
}

static void PumpLayout(Window window)
{
    window.UpdateLayout();
    PumpDispatcher();
    window.UpdateLayout();
}

static void PumpDispatcher()
{
    var frame = new DispatcherFrame();
    _ = Dispatcher.CurrentDispatcher.BeginInvoke(
        DispatcherPriority.Background,
        new DispatcherOperationCallback(value =>
        {
            ((DispatcherFrame)value!).Continue = false;
            return null;
        }),
        frame);
    Dispatcher.PushFrame(frame);
}

static CredentialDescriptor WriteClientState(string state, string clientId)
{
    var descriptor = Descriptor(clientId, clientId);
    var descriptors = new CredentialDescriptorStore(
        Path.Combine(state, "configuration", "installed-clients.json"));
    descriptors.Upsert(descriptor);
    var configurations = new AgentAccessInstalledMcpConfigurationStore(state);
    _ = configurations.WriteAsync(Configuration(clientId))
        .GetAwaiter().GetResult();
    return descriptor;
}

static CredentialDescriptor Descriptor(string target, string clientId) =>
    new(
        target,
        clientId,
        "Control Center self-test client",
        DateTimeOffset.UnixEpoch);

static InstalledMcpConfiguration Configuration(string clientId) =>
    new(
        "1.0",
        @"C:\AgentAccess.Bootstrap.exe",
        ["launch", "mcp"],
        "agentaccess-external-v1",
        clientId,
        clientId,
        EnableActions: false);

static void WithIsolatedControlCenterState(Action<string, string> action)
{
    var previousProduct = Environment.GetEnvironmentVariable(
        WindowsInstallationRoots.ProductRootEnvironmentVariable);
    var previousState = Environment.GetEnvironmentVariable(
        WindowsInstallationRoots.StateRootEnvironmentVariable);
    var root = Path.Combine(
        Path.GetTempPath(),
        "AgentAccess-control-center-state-" + Guid.NewGuid().ToString("N"));
    var product = Path.Combine(root, "product");
    var state = Path.Combine(root, "state");
    try
    {
        Directory.CreateDirectory(product);
        Directory.CreateDirectory(state);
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.ProductRootEnvironmentVariable,
            product);
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.StateRootEnvironmentVariable,
            state);
        action(product, state);
    }
    finally
    {
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.ProductRootEnvironmentVariable,
            previousProduct);
        Environment.SetEnvironmentVariable(
            WindowsInstallationRoots.StateRootEnvironmentVariable,
            previousState);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

static string StateDigest(string state)
{
    var lines = Directory.GetFiles(state, "*", SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .Select(path =>
        {
            var relative = Path.GetRelativePath(state, path)
                .Replace(Path.DirectorySeparatorChar, '/');
            var bytes = File.ReadAllBytes(path);
            return $"{relative}|{bytes.Length}|{Convert.ToHexString(SHA256.HashData(bytes))}";
        });
    return Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
}

static void ExpectContract(string expectedCode, Action action)
{
    try
    {
        action();
        throw new InvalidOperationException(
            $"Expected contract failure {expectedCode}.");
    }
    catch (InstallationContractException ex) when (ex.ErrorCode == expectedCode)
    {
    }
}

string Source(string relativePath) =>
    File.ReadAllText(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

static string FindRepositoryRoot()
{
    var current = new DirectoryInfo(AppContext.BaseDirectory);
    while (current is not null)
    {
        if (File.Exists(Path.Combine(current.FullName, "AgentAccess.sln")))
        {
            return current.FullName;
        }
        current = current.Parent;
    }
    throw new InvalidOperationException("Repository root was not found.");
}

static void Match(string text, string pattern)
{
    if (!Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline))
    {
        throw new InvalidOperationException($"Expected pattern: {pattern}");
    }
}

static void NoMatch(string text, string pattern)
{
    if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline))
    {
        throw new InvalidOperationException($"Forbidden pattern: {pattern}");
    }
}

static void True(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}

static void False(bool value, string message) => True(!value, message);

static void Equal(IEnumerable<string> expected, IEnumerable<string> actual)
{
    var left = expected.ToArray();
    var right = actual.ToArray();
    if (!left.SequenceEqual(right, StringComparer.Ordinal))
    {
        throw new InvalidOperationException(
            $"Expected [{string.Join(", ", left)}], received [{string.Join(", ", right)}].");
    }
}

internal static class ControlCenterNativeMethods
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(nint handle);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint handle);
}
