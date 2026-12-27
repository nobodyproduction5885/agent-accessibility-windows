using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AgentAccess.Authorization;

namespace AgentAccess.ApprovalDesk;

public partial class MainWindow : Window
{
    private readonly HttpClient _http;
    private readonly DispatcherTimer _timer;
    private readonly Func<ApprovalRow, bool, bool> _confirmDecision;
    private readonly JsonSerializerOptions _json =
        AuthorizationJson.CreateOptions();
    private int _refreshing;

    public MainWindow()
        : this(
            enableAutomaticRefresh: true,
            messageHandler: null,
            confirmDecision: null)
    {
    }

    internal MainWindow(
        bool enableAutomaticRefresh,
        HttpMessageHandler? messageHandler = null,
        Func<ApprovalRow, bool, bool>? confirmDecision = null)
    {
        InitializeComponent();
        _http = messageHandler is null
            ? new HttpClient()
            : new HttpClient(messageHandler, disposeHandler: true);
        _http.Timeout = TimeSpan.FromSeconds(15);
        _confirmDecision = confirmDecision ?? ConfirmWithOperator;
        DataContext = this;
        UrlTextBox.Text = Environment.GetEnvironmentVariable(
            "AGENTACCESS_SECURE_URL")
            ?? "http://127.0.0.1:8766";
        ClientIdTextBox.Text = Environment.GetEnvironmentVariable(
            "AGENTACCESS_APPROVER_CLIENT_ID")
            ?? string.Empty;
        SecretPasswordBox.Password = Environment.GetEnvironmentVariable(
            "AGENTACCESS_APPROVER_SECRET")
            ?? string.Empty;
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _timer.Tick += async (_, _) => await RefreshAsync(silent: true);
        if (enableAutomaticRefresh)
        {
            Loaded += async (_, _) =>
            {
                _timer.Start();
                await RefreshAsync(silent: true);
            };
        }

        Closed += (_, _) =>
        {
            _timer.Stop();
            _http.Dispose();
        };
    }

    public ObservableCollection<ApprovalRow> Approvals { get; } = new();

    private async void Refresh_Click(
        object sender,
        RoutedEventArgs e) =>
        await RefreshAsync(silent: false);

    private async void Approve_Click(
        object sender,
        RoutedEventArgs e) =>
        await DecideAsync(approved: true);

    private async void Deny_Click(
        object sender,
        RoutedEventArgs e) =>
        await DecideAsync(approved: false);

    private async Task RefreshAsync(bool silent)
    {
        if (Interlocked.Exchange(ref _refreshing, 1) != 0)
        {
            return;
        }

        try
        {
            using var request = CreateRequest(
                HttpMethod.Get,
                "/v1/authorization/approvals");
            using var response = await _http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var records = await response.Content.ReadFromJsonAsync<
                AgentAccessApprovalRecord[]>(_json)
                ?? Array.Empty<AgentAccessApprovalRecord>();
            var selected = (ApprovalGrid.SelectedItem as ApprovalRow)
                ?.ApprovalId;
            Approvals.Clear();
            foreach (var record in records)
            {
                Approvals.Add(new ApprovalRow(record));
            }

            if (selected is not null)
            {
                ApprovalGrid.SelectedItem = Approvals.FirstOrDefault(row =>
                    string.Equals(
                        row.ApprovalId,
                        selected,
                        StringComparison.Ordinal));
            }

            StatusTextBlock.Text =
                $"{Approvals.Count} pending approval(s). Last refresh: {DateTimeOffset.UtcNow:O}";
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                MessageBox.Show(
                    this,
                    ex.Message,
                    "Approval refresh failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }

            StatusTextBlock.Text =
                $"Refresh failed: {ex.Message}";
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }

    private async Task DecideAsync(bool approved)
    {
        if (ApprovalGrid.SelectedItem is not ApprovalRow row)
        {
            MessageBox.Show(
                this,
                "Select one pending approval.",
                "No approval selected",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!_confirmDecision(row, approved))
        {
            return;
        }

        try
        {
            using var request = CreateRequest(
                HttpMethod.Post,
                $"/v1/authorization/approvals/{Uri.EscapeDataString(row.ApprovalId)}/decision");
            request.Content = JsonContent.Create(
                new DecideAgentAccessApprovalRequest(
                    approved,
                    string.IsNullOrWhiteSpace(NoteTextBox.Text)
                        ? null
                        : NoteTextBox.Text.Trim()),
                options: _json);
            using var response = await _http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            NoteTextBox.Clear();
            await RefreshAsync(silent: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                ex.Message,
                "Approval decision failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private bool ConfirmWithOperator(ApprovalRow row, bool approved)
    {
        var action = approved ? "approve" : "deny";
        return MessageBox.Show(
            this,
            $"{action} this exact request?\n\n"
                + $"Process: {row.ProcessName}\n"
                + $"Window: {row.WindowTitle}\n"
                + $"Element: {row.ElementName}\n"
                + $"Action: {row.Action}\n"
                + $"Risk: {row.Risk}",
            "Confirm operator decision",
            MessageBoxButton.YesNo,
            approved ? MessageBoxImage.Warning : MessageBoxImage.Question)
            == MessageBoxResult.Yes;
    }

    private HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath)
    {
        if (!Uri.TryCreate(
            UrlTextBox.Text.TrimEnd('/') + relativePath,
            UriKind.Absolute,
            out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp
                && uri.Scheme != Uri.UriSchemeHttps)
            || !IsLoopback(uri))
        {
            throw new InvalidOperationException(
                "Secure API URL must be loopback HTTP(S).");
        }

        if (string.IsNullOrWhiteSpace(ClientIdTextBox.Text)
            || string.IsNullOrWhiteSpace(SecretPasswordBox.Password))
        {
            throw new InvalidOperationException(
                "Approval client ID and secret are required.");
        }

        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add(
            "X-AgentAccess-Client-Id",
            ClientIdTextBox.Text.Trim());
        request.Headers.Add(
            "X-AgentAccess-Client-Secret",
            SecretPasswordBox.Password);
        return request;
    }

    private static bool IsLoopback(Uri uri)
    {
        if (uri.IsLoopback)
        {
            return true;
        }

        return IPAddress.TryParse(uri.Host, out var address)
            && IPAddress.IsLoopback(address);
    }

}

public sealed class ApprovalRow
{
    public ApprovalRow(AgentAccessApprovalRecord record)
    {
        ApprovalId = record.ApprovalId;
        RequestingClientId = record.RequestingClientId;
        CreatedAtUtc = record.CreatedAtUtc.ToString("u");
        ExpiresAtUtc = record.ExpiresAtUtc.ToString("u");
        ProcessName = record.DisplayTarget.ProcessName ?? "(unknown)";
        WindowTitle = record.DisplayTarget.WindowTitle ?? "(not provided)";
        ElementName = record.DisplayTarget.ElementName ?? "(not provided)";
        Action = record.DisplayTarget.Action?.ToString() ?? "(none)";
        Risk = record.DisplayTarget.Risk?.ToString() ?? "(none)";
    }

    public string ApprovalId { get; }
    public string RequestingClientId { get; }
    public string CreatedAtUtc { get; }
    public string ExpiresAtUtc { get; }
    public string ProcessName { get; }
    public string WindowTitle { get; }
    public string ElementName { get; }
    public string Action { get; }
    public string Risk { get; }
}
