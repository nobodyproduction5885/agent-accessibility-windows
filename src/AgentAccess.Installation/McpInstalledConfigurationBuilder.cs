using System.Text.Json;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public static class McpInstalledConfigurationBuilder
{
    public static InstalledMcpConfiguration Create(
        string bootstrapCommand,
        string pipeName,
        string clientId,
        string credentialTarget,
        bool enableActions = false)
    {
        var configuration = new InstalledMcpConfiguration(
            AgentAccessInstallationVersion.InstalledMcpSchema,
            Path.GetFullPath(bootstrapCommand),
            ["launch", "mcp"],
            pipeName,
            clientId,
            credentialTarget,
            enableActions);
        InstallationValidators.ValidateInstalledMcpConfiguration(configuration);
        return configuration;
    }

    public static string Serialize(InstalledMcpConfiguration configuration)
    {
        InstallationValidators.ValidateInstalledMcpConfiguration(configuration);
        var json = JsonSerializer.Serialize(
            configuration,
            InstallationJson.CreateOptions(writeIndented: true));
        if (json.Contains("secret", StringComparison.OrdinalIgnoreCase))
        {
            throw new InstallationContractException(
                "INSTALLATION_MCP_CONFIGURATION_SECRET_REJECTED",
                "Installed MCP configuration must not contain a client secret.");
        }
        return json + Environment.NewLine;
    }
}
