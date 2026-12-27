using System.Text;
using System.Text.Json;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Onboarding;

public sealed class AgentAccessInstalledMcpConfigurationStore
{
    private readonly string _stateRoot;

    public AgentAccessInstalledMcpConfigurationStore(string stateRoot)
    {
        _stateRoot = InstallationFileSafety.NormalizeAbsoluteRoot(
            stateRoot,
            nameof(stateRoot));
    }

    public string GetPath(string clientId)
    {
        var normalized = AgentAccess.Credentials
            .AgentAccessCredentialTargetPolicy
            .NormalizeClientId(clientId);
        return Path.Combine(
            _stateRoot,
            "configuration",
            "mcp",
            normalized + ".json");
    }

    public async Task<string> WriteAsync(
        InstalledMcpConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        var validated = AgentAccessOnboardingValidation
            .ValidateConfiguration(configuration);
        var path = GetPath(validated.ClientId);
        var directory = Path.GetDirectoryName(path)
            ?? throw Failure("ONBOARDING_CONFIGURATION_PATH_INVALID");
        Directory.CreateDirectory(directory);
        InstallationFileSafety.EnsurePathWithoutReparsePoints(
            directory,
            _stateRoot,
            requireExists: true);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var json = JsonSerializer.Serialize(
                validated,
                InstallationJson.CreateOptions(writeIndented: true));
            var bytes = new UTF8Encoding(false).GetBytes(
                json + Environment.NewLine);
            if (bytes.Length > 64 * 1024)
            {
                throw Failure("ONBOARDING_CONFIGURATION_TOO_LARGE");
            }

            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                16 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken)
                    .ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
            {
                File.Replace(temporary, path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temporary, path);
            }
            return path;
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch
            {
                // Explicit onboarding recovery detects owned temporary files.
            }
        }
    }

    public async Task<InstalledMcpConfiguration> ReadAsync(
        string clientId,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(clientId);
        InstallationFileSafety.EnsurePathWithoutReparsePoints(
            path,
            _stateRoot,
            requireExists: true);
        var info = new FileInfo(path);
        if (info.Length is <= 0 or > 64 * 1024)
        {
            throw Failure("ONBOARDING_CONFIGURATION_INVALID");
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken)
            .ConfigureAwait(false);
        var value = InstallationJson.Deserialize<InstalledMcpConfiguration>(bytes);
        var validated = AgentAccessOnboardingValidation
            .ValidateConfiguration(value);
        if (!string.Equals(
                validated.ClientId,
                clientId,
                StringComparison.Ordinal))
        {
            throw Failure("ONBOARDING_CONFIGURATION_CLIENT_MISMATCH");
        }
        return validated;
    }

    public bool Delete(string clientId)
    {
        var path = GetPath(clientId);
        if (!File.Exists(path))
        {
            return false;
        }
        InstallationFileSafety.EnsurePathWithoutReparsePoints(
            path,
            _stateRoot,
            requireExists: true);
        File.Delete(path);
        return true;
    }

    private static AgentAccessOnboardingException Failure(string code) =>
        new(code, "The installed MCP configuration failed closed.");
}
