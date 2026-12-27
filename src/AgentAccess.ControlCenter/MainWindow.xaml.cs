using System.IO;
using System.Text;
using System.Windows;
using AgentAccess.Installation.Contracts;
using Microsoft.Win32;

namespace AgentAccess.ControlCenter;

public partial class MainWindow : Window
{
    private readonly ControlCenterCoordinator _coordinator;
    private int _busy;

    public MainWindow()
        : this(new ControlCenterCoordinator(), runStartupRefresh: true)
    {
    }

    internal MainWindow(
        ControlCenterCoordinator coordinator,
        bool runStartupRefresh)
    {
        InitializeComponent();
        _coordinator = coordinator;
        if (runStartupRefresh)
        {
            Loaded += OnLoaded;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await RunAsync(async () =>
        {
            var descriptor = _coordinator.GetInstalledClient();
            ApplyInstalledClient(descriptor);
            if (descriptor is not null)
            {
                McpConfiguration.Text = await _coordinator
                    .CreateMcpConfigurationAsync(descriptor.Target);
            }

            return await _coordinator.RefreshAsync();
        });
    }

    private async Task RunAsync(Func<Task<string>> action)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        IsEnabled = false;
        try
        {
            StatusText.Text = await action();
        }
        catch (Exception ex)
        {
            StatusText.Text = BoundedError(ex);
        }
        finally
        {
            IsEnabled = true;
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync(_coordinator.RefreshAsync);
    private async void Start_Click(object sender, RoutedEventArgs e) => await RunAsync(_coordinator.StartRuntimeAsync);
    private async void Stop_Click(object sender, RoutedEventArgs e) => await ConfirmAndRunAsync("Stop owned AgentAccess processes?", () => _coordinator.StopRuntimeAsync(confirmed: true));
    private async void Restart_Click(object sender, RoutedEventArgs e) => await ConfirmAndRunAsync("Restart owned AgentAccess processes?", () => _coordinator.RestartRuntimeAsync(confirmed: true));
    private async void AgentView_Click(object sender, RoutedEventArgs e) => await RunAsync(() => _coordinator.OpenAsync(PackageFileRole.AgentView));
    private async void ApprovalDesk_Click(object sender, RoutedEventArgs e) => await RunAsync(() => _coordinator.OpenAsync(PackageFileRole.ApprovalDesk));

    private async void Enroll_Click(object sender, RoutedEventArgs e)
    {
        if (!Confirm("Enroll this exact installed MCP executable identity?"))
        {
            return;
        }
        await RunAsync(async () =>
        {
            var descriptor = await _coordinator.EnrollAsync(
                ClientDisplayName.Text,
                confirmed: true);
            ApplyInstalledClient(descriptor);
            McpConfiguration.Text = await _coordinator
                .CreateMcpConfigurationAsync(descriptor.Target);
            return "Installed MCP client enrolled. The one-time secret was written directly to the Windows vault.";
        });
    }

    private async void Rotate_Click(object sender, RoutedEventArgs e) =>
        await ConfirmAndRunAsync("Rotate the installed MCP client secret?", async () =>
        {
            await _coordinator.RotateAsync(
                CredentialTarget.Text,
                confirmed: true);
            return "Installed MCP client secret rotated and verified.";
        });

    private async void Revoke_Click(object sender, RoutedEventArgs e) =>
        await ConfirmAndRunAsync("Revoke the installed MCP client?", async () =>
        {
            await _coordinator.RevokeAsync(
                CredentialTarget.Text,
                confirmed: true);
            ApplyInstalledClient(descriptor: null);
            return "Installed MCP client revoked.";
        });

    private async void CopyMcp_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync(async () =>
        {
            var configuration = await _coordinator
                .CreateMcpConfigurationAsync(CredentialTarget.Text);
            Clipboard.SetText(configuration, TextDataFormat.UnicodeText);
            McpConfiguration.Text = configuration;
            return "Secret-free MCP configuration copied.";
        });
    }

    private void SelectBundle_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select release.manifest.json from a local signed AgentAccess bundle",
            Filter = "AgentAccess release manifest|release.manifest.json",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            BundlePath.Text = Path.GetDirectoryName(dialog.FileName) ?? string.Empty;
        }
    }

    private async void Verify_Click(object sender, RoutedEventArgs e) => await RunAsync(_coordinator.VerifyAsync);
    private async void Repair_Click(object sender, RoutedEventArgs e) => await ConfirmAndRunAsync("Repair from the selected verified local bundle?", () => _coordinator.RepairAsync(BundlePath.Text, confirmed: true));
    private async void Update_Click(object sender, RoutedEventArgs e) => await ConfirmAndRunAsync("Install the selected local signed update?", () => _coordinator.UpdateAsync(BundlePath.Text, confirmed: true));
    private async void Rollback_Click(object sender, RoutedEventArgs e) => await ConfirmAndRunAsync("Roll back to the retained verified version?", () => _coordinator.RollbackAsync(confirmed: true));
    private async void Uninstall_Click(object sender, RoutedEventArgs e) => await ConfirmAndRunAsync("Uninstall AgentAccess from the selected verified local bundle while preserving user state?", () => _coordinator.UninstallAsync(BundlePath.Text, confirmed: true));

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save privacy-safe AgentAccess diagnostics",
            FileName = "agentaccess-installation-diagnostic.json",
            Filter = "JSON|*.json",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            File.WriteAllText(dialog.FileName, _coordinator.DiagnosticsJson(), new UTF8Encoding(false));
            StatusText.Text = "Privacy-safe diagnostics exported.";
        }
    }

    internal void ApplyInstalledClient(CredentialDescriptor? descriptor)
    {
        ClientId.Text = descriptor?.ClientId ?? string.Empty;
        CredentialTarget.Text = descriptor?.Target ?? string.Empty;
        if (descriptor is null)
        {
            McpConfiguration.Clear();
        }
    }

    private async Task ConfirmAndRunAsync(string prompt, Func<Task<string>> action)
    {
        if (Confirm(prompt))
        {
            await RunAsync(action);
        }
    }

    private bool Confirm(string prompt) =>
        MessageBox.Show(
            this,
            prompt,
            "AgentAccess",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    private static string BoundedError(Exception exception)
    {
        var code = exception is InstallationContractException contract
            ? contract.ErrorCode
            : "INSTALLATION_CONTROL_FAILED";
        return code.Length <= 96 ? code : "INSTALLATION_CONTROL_FAILED";
    }
}
