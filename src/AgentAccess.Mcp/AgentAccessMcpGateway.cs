using System.Text.Json;
using AgentAccess.External.Client;
using AgentAccess.External.Protocol;

namespace AgentAccess.Mcp;

public sealed class AgentAccessMcpGateway : IAsyncDisposable
{
    private readonly AgentAccessMcpOptions _options;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private ExternalGatewayClient? _client;
    private int _disposed;

    public AgentAccessMcpGateway(AgentAccessMcpOptions options)
    {
        _options = options.Validate();
    }

    public bool ActionsEnabled => _options.EnableActions;

    public async Task<string> SendAsync<TRequest>(
        ExternalOperation operation,
        TRequest request,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        var client = await GetClientAsync(cancellationToken)
            .ConfigureAwait(false);
        if (operation == ExternalOperation.ActionExecute
            && (!_options.EnableActions
                || client.Ready?.ActionsAvailable != true))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_ACTIONS_DISABLED",
                "AgentAccess MCP actions are not enabled by both the local adapter and external gateway.");
        }

        try
        {
            var response = await client.SendAsync(
                operation,
                request,
                idempotencyKey,
                cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Serialize(new
            {
                response.StatusCode,
                response.ContentType,
                body = response.Body
            }, ExternalJson.Options);
        }
        catch
        {
            await ResetClientAsync(client).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ExternalGatewayClient> GetClientAsync(
        CancellationToken cancellationToken)
    {
        if (_client is { IsConnected: true } connected)
        {
            return connected;
        }

        await _connectGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            if (_client is { IsConnected: true } existing)
            {
                return existing;
            }

            if (_client is not null)
            {
                await _client.DisposeAsync().ConfigureAwait(false);
            }

            var client = new ExternalGatewayClient(
                _options.ToClientOptions());
            await client.ConnectAsync(cancellationToken)
                .ConfigureAwait(false);
            _client = client;
            return client;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task ResetClientAsync(
        ExternalGatewayClient failedClient)
    {
        await _connectGate.WaitAsync(CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_client, failedClient))
            {
                _client = null;
            }
        }
        finally
        {
            _connectGate.Release();
        }

        await failedClient.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _connectGate.WaitAsync(CancellationToken.None)
            .ConfigureAwait(false);
        ExternalGatewayClient? client;
        try
        {
            client = _client;
            _client = null;
        }
        finally
        {
            _connectGate.Release();
        }

        if (client is not null)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }
}
