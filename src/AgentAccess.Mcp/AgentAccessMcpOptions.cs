using System.Text;
using AgentAccess.Credentials;
using AgentAccess.External.Client;

namespace AgentAccess.Mcp;

public sealed record AgentAccessMcpOptions(
    string PipeName,
    string ClientId,
    string ClientSecret,
    string ServerExecutablePath,
    string? ServerExecutableSha256,
    bool EnableActions,
    TimeSpan ConnectTimeout,
    TimeSpan RequestTimeout)
{
    public static AgentAccessMcpOptions FromEnvironment()
    {
        var pipeName = Require("AGENTACCESS_MCP_PIPE_NAME");
        var clientId = Require("AGENTACCESS_MCP_CLIENT_ID");
        var clientSecret = Require("AGENTACCESS_MCP_CLIENT_SECRET");
        return Create(pipeName, clientId, clientSecret);
    }

    public static async Task<AgentAccessMcpOptions> FromEnvironmentAsync(
        ICredentialVault vault,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vault);
        var pipeName = Require("AGENTACCESS_MCP_PIPE_NAME");
        var clientId = Require("AGENTACCESS_MCP_CLIENT_ID");
        var credentialTarget = Environment.GetEnvironmentVariable(
            "AGENTACCESS_MCP_CREDENTIAL_TARGET");
        if (string.IsNullOrWhiteSpace(credentialTarget))
        {
            return Create(
                pipeName,
                clientId,
                Require("AGENTACCESS_MCP_CLIENT_SECRET"));
        }
        using var secret = await vault.ReadAsync(
            credentialTarget,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The installed AgentAccess MCP credential is unavailable.");
        var text = Encoding.UTF8.GetString(secret.Bytes.Span);
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
        {
            throw new InvalidOperationException(
                "The installed AgentAccess MCP credential is invalid.");
        }
        return Create(pipeName, clientId, text);
    }

    private static AgentAccessMcpOptions Create(
        string pipeName,
        string clientId,
        string clientSecret)
    {
        var serverExecutablePath = Require("AGENTACCESS_MCP_SERVER_EXECUTABLE");
        var serverExecutableSha256 = Optional("AGENTACCESS_MCP_SERVER_SHA256");
        var enableActions = string.Equals(
            Environment.GetEnvironmentVariable("AGENTACCESS_MCP_ENABLE_ACTIONS"),
            "1",
            StringComparison.Ordinal);
        var timeout = ReadInt(
            "AGENTACCESS_MCP_REQUEST_TIMEOUT_SECONDS",
            15,
            1,
            300);
        return new AgentAccessMcpOptions(
            pipeName,
            clientId,
            clientSecret,
            serverExecutablePath,
            serverExecutableSha256,
            enableActions,
            TimeSpan.FromSeconds(Math.Min(timeout, 60)),
            TimeSpan.FromSeconds(timeout)).Validate();
    }

    public AgentAccessMcpOptions Validate()
    {
        _ = ToClientOptions().Validate();
        return this;
    }

    public ExternalClientOptions ToClientOptions() =>
        new(
            PipeName,
            ClientId,
            ClientSecret,
            ServerExecutablePath,
            ServerExecutableSha256,
            "AgentAccess.Mcp",
            AgentAccess.Core.AgentAccessVersion.Product,
            ConnectTimeout,
            RequestTimeout);

    private static string Require(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException(
                "Required AgentAccess MCP local configuration is missing.")
            : value;
    }

    private static string? Optional(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static int ReadInt(
        string name,
        int fallback,
        int minimum,
        int maximum)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        return int.TryParse(value, out var parsed)
            && parsed >= minimum
            && parsed <= maximum
                ? parsed
                : throw new InvalidOperationException(
                    "AgentAccess MCP timeout configuration is invalid.");
    }
}
