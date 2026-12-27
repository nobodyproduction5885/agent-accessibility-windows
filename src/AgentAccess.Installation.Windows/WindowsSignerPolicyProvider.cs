using System.Reflection;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public static class WindowsSignerPolicyProvider
{
    private const int MaximumPolicyBytes = 256 * 1024;

    public static SignerPolicy LoadEmbedded(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var resource = assembly.GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith(
                "signer-policy.json",
                StringComparison.OrdinalIgnoreCase))
            ?? throw new InstallationContractException(
                "INSTALLATION_SIGNER_POLICY_MISSING",
                "The embedded signer policy is missing.");
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InstallationContractException(
                "INSTALLATION_SIGNER_POLICY_MISSING",
                "The embedded signer policy is unavailable.");
        return LoadStream(stream);
    }

    public static SignerPolicy LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        if (!info.Exists
            || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InstallationContractException(
                "INSTALLATION_SIGNER_POLICY_MISSING",
                "The signer policy file is unavailable.");
        }
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            16 * 1024,
            FileOptions.SequentialScan);
        return LoadStream(stream);
    }

    private static SignerPolicy LoadStream(Stream stream)
    {
        if (!stream.CanSeek || stream.Length is < 1 or > MaximumPolicyBytes)
        {
            throw new InstallationContractException(
                "INSTALLATION_SIGNER_POLICY_INVALID",
                "The embedded signer policy exceeds its bound.");
        }
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        var policy = InstallationJson.Deserialize<SignerPolicy>(bytes);
        InstallationValidators.ValidateSignerPolicy(policy);
        if (policy.AllowedCertificateThumbprints.All(value =>
            value.All(character => character == '0')))
        {
            throw new InstallationContractException(
                "INSTALLATION_SIGNER_POLICY_PLACEHOLDER",
                "The embedded signer policy was not materialized for this build.");
        }
        return policy;
    }
}
