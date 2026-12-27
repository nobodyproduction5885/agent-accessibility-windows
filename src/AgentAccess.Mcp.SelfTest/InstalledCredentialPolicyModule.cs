using System.Runtime.CompilerServices;

internal static class InstalledCredentialPolicyModule
{
    [ModuleInitializer]
    internal static void ValidateInstalledCredentialPolicy()
    {
        var root = FindRepositoryRoot();
        var options = File.ReadAllText(Path.Combine(
            root,
            "src",
            "AgentAccess.Mcp",
            "AgentAccessMcpOptions.cs"));
        var project = File.ReadAllText(Path.Combine(
            root,
            "src",
            "AgentAccess.Mcp",
            "AgentAccess.Mcp.csproj"));
        var program = File.ReadAllText(Path.Combine(
            root,
            "src",
            "AgentAccess.Mcp",
            "Program.cs"));
        var vault = File.ReadAllText(Path.Combine(
            root,
            "src",
            "AgentAccess.Credentials.Windows",
            "WindowsCredentialVault.cs"));
        var builder = File.ReadAllText(Path.Combine(
            root,
            "src",
            "AgentAccess.Installation",
            "McpInstalledConfigurationBuilder.cs"));
        var schema = File.ReadAllText(Path.Combine(
            root,
            "schemas",
            "installed-mcp-config.schema.json"));

        Require(
            options.Contains("AGENTACCESS_MCP_CREDENTIAL_TARGET", StringComparison.Ordinal),
            "MCP startup must support a Windows-protected credential target.");
        Require(
            program.Contains("new WindowsCredentialVault()", StringComparison.Ordinal)
            && program.Contains("FromEnvironmentAsync", StringComparison.Ordinal),
            "MCP startup must retrieve installed credentials through Windows Credential Manager.");
        Require(
            options.Contains("using var secret = await vault.ReadAsync", StringComparison.Ordinal)
            && options.Contains("secret.Bytes.Span", StringComparison.Ordinal)
            && vault.Contains("CryptographicOperations.ZeroMemory", StringComparison.Ordinal),
            "MCP startup must dispose the canonical vault buffer, which must zero its credential bytes.");
        Require(
            project.Contains("AgentAccess.Credentials.Windows", StringComparison.Ordinal),
            "MCP package must include the protected credential implementation.");
        Require(
            builder.Contains("credentialTarget", StringComparison.Ordinal)
            && schema.Contains("\"credentialTarget\"", StringComparison.Ordinal)
            && !schema.Contains("clientSecret", StringComparison.OrdinalIgnoreCase),
            "Installed MCP configuration must reference a credential target without embedding the client secret.");
        Console.WriteLine("PASS MCP installed protected credential policy");
    }

    private static string FindRepositoryRoot()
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

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
