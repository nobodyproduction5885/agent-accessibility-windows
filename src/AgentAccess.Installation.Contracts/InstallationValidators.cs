using System.Text.RegularExpressions;

namespace AgentAccess.Installation.Contracts;

public static partial class InstallationValidators
{
    private static readonly PackageFileRole[] RequiredProductionRoles =
    [
        PackageFileRole.Bootstrap,
        PackageFileRole.Setup,
        PackageFileRole.SecureHost,
        PackageFileRole.ProviderWorker,
        PackageFileRole.McpAdapter,
        PackageFileRole.ClientCli,
        PackageFileRole.AdminCli,
        PackageFileRole.AgentView,
        PackageFileRole.ApprovalDesk,
        PackageFileRole.ControlCenter,
        PackageFileRole.Sbom
    ];

    public static void ValidateManifest(ReleaseManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (!string.Equals(manifest.SchemaVersion, AgentAccessInstallationVersion.ManifestSchema, StringComparison.Ordinal)
            || !string.Equals(manifest.ProductId, AgentAccessInstallationVersion.ProductId, StringComparison.Ordinal)
            || !IsVersion(manifest.ProductVersion)
            || !IsVersion(manifest.MinimumRollbackVersion)
            || !IsIdentifier(manifest.PackageId)
            || !IsIdentifier(manifest.SignerPolicyId)
            || !Enum.IsDefined(manifest.Architecture)
            || manifest.CompatibilityVersion < 1
            || manifest.StateMigrationVersion < 1
            || manifest.Files is null
            || manifest.Files.Count is < 1 or > AgentAccessInstallationVersion.MaximumManifestFiles
            || manifest.EntryPoints is null
            || manifest.EntryPoints.Count is < 1 or > 64)
        {
            throw Invalid("INSTALLATION_MANIFEST_INVALID");
        }

        var normalizedSbom = InstallationPathPolicy.NormalizeManifestPath(manifest.SbomPath);
        RequireSha256(manifest.SbomSha256);
        var pathKeys = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;
        string? previousPath = null;
        foreach (var file in manifest.Files)
        {
            if (file is null || !Enum.IsDefined(file.Role) || file.Size < 0)
            {
                throw Invalid("INSTALLATION_FILE_INVALID");
            }
            var normalized = InstallationPathPolicy.NormalizeManifestPath(file.Path);
            if (!pathKeys.Add(InstallationPathPolicy.ComparisonKey(normalized))
                || InstallationPathPolicy.IsForbiddenProductionPath(normalized))
            {
                throw Invalid("INSTALLATION_FILE_INVALID");
            }
            if (previousPath is not null
                && StringComparer.OrdinalIgnoreCase.Compare(previousPath, normalized) >= 0)
            {
                throw Invalid("INSTALLATION_FILE_ORDER_INVALID");
            }
            previousPath = normalized;
            RequireSha256(file.Sha256);
            totalBytes = checked(totalBytes + file.Size);
            if (totalBytes > AgentAccessInstallationVersion.MaximumPayloadBytes
                || InstallationPathPolicy.IsExecutableOrLibrary(normalized)
                    && !file.AuthenticodeRequired)
            {
                throw Invalid("INSTALLATION_FILE_INVALID");
            }
        }

        foreach (var role in RequiredProductionRoles)
        {
            if (manifest.Files.Count(file => file.Role == role) != 1)
            {
                throw Invalid("INSTALLATION_REQUIRED_ROLE_INVALID");
            }
        }

        var entryRoles = new HashSet<PackageFileRole>();
        PackageFileRole? previousEntryRole = null;
        foreach (var entry in manifest.EntryPoints)
        {
            var normalized = InstallationPathPolicy.NormalizeManifestPath(entry.Path);
            if (!entryRoles.Add(entry.Role)
                || previousEntryRole is not null
                    && entry.Role <= previousEntryRole.Value
                || !manifest.Files.Any(file =>
                    file.Role == entry.Role
                    && string.Equals(
                        InstallationPathPolicy.ComparisonKey(file.Path),
                        InstallationPathPolicy.ComparisonKey(normalized),
                        StringComparison.Ordinal))
                || entry.Arguments is { Count: > 32 }
                || entry.Arguments?.Any(argument =>
                    argument is null
                    || argument.Length > 256
                    || argument.Any(char.IsControl)) == true)
            {
                throw Invalid("INSTALLATION_ENTRY_POINT_INVALID");
            }
            previousEntryRole = entry.Role;
        }

        foreach (var role in RequiredProductionRoles.Where(
            value => value != PackageFileRole.Sbom))
        {
            if (!entryRoles.Contains(role))
            {
                throw Invalid("INSTALLATION_ENTRY_POINT_INVALID");
            }
        }

        var sbom = manifest.Files.Single(file => file.Role == PackageFileRole.Sbom);
        if (!string.Equals(
                InstallationPathPolicy.ComparisonKey(sbom.Path),
                InstallationPathPolicy.ComparisonKey(normalizedSbom),
                StringComparison.Ordinal)
            || !string.Equals(sbom.Sha256, manifest.SbomSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("INSTALLATION_SBOM_INVALID");
        }
    }

    public static void ValidateSignerPolicy(SignerPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!string.Equals(
                policy.SchemaVersion,
                AgentAccessInstallationVersion.ManifestSchema,
                StringComparison.Ordinal)
            || !IsIdentifier(policy.PolicyId)
            || !Enum.IsDefined(policy.Profile)
            || string.IsNullOrWhiteSpace(policy.PublisherSubject)
            || policy.PublisherSubject.Length > 512
            || policy.PublisherSubject.Any(char.IsControl)
            || policy.AllowedCertificateThumbprints is null
            || policy.AllowedCertificateThumbprints.Count is < 1 or > 16
            || policy.AllowedCertificateThumbprints.Any(value => !IsThumbprint(value))
            || policy.AllowedSignatureAlgorithms is null
            || policy.AllowedSignatureAlgorithms.Count is < 1 or > 8
            || policy.AllowedSignatureAlgorithms.Any(value => !IsIdentifier(value))
            || policy.AuthenticodeRequiredRoles is null
            || policy.AuthenticodeRequiredRoles.Count is < 1 or > 32
            || policy.AuthenticodeRequiredRoles.Distinct().Count() != policy.AuthenticodeRequiredRoles.Count
            || policy.AuthenticodeRequiredRoles.Any(role => !Enum.IsDefined(role))
            || !IsVersion(policy.MinimumProductVersion))
        {
            throw Invalid("INSTALLATION_SIGNER_POLICY_INVALID");
        }
    }

    public static void ValidateSignatureEnvelope(ManifestSignatureEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!string.Equals(envelope.SchemaVersion, AgentAccessInstallationVersion.SignatureSchema, StringComparison.Ordinal)
            || !IsIdentifier(envelope.PolicyId)
            || !Enum.IsDefined(envelope.Algorithm)
            || !TryDecodeBounded(envelope.SignerCertificateBase64, AgentAccessInstallationVersion.MaximumSignerCertificateBytes)
            || !TryDecodeBounded(envelope.SignatureBase64, AgentAccessInstallationVersion.MaximumSignatureBytes)
            || envelope.TimestampTokenBase64 is not null
                && !TryDecodeBounded(
                    envelope.TimestampTokenBase64,
                    AgentAccessInstallationVersion.MaximumManifestBytes))
        {
            throw Invalid("INSTALLATION_SIGNATURE_INVALID");
        }
        RequireSha256(envelope.ManifestSha256);
    }

    public static void ValidateActiveRecord(ActiveVersionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!string.Equals(record.SchemaVersion, AgentAccessInstallationVersion.ActiveRecordSchema, StringComparison.Ordinal)
            || !string.Equals(record.ProductId, AgentAccessInstallationVersion.ProductId, StringComparison.Ordinal)
            || !IsVersion(record.ActiveVersion)
            || !IsIdentifier(record.ActivePackageId)
            || record.Generation < 1
            || (record.RollbackVersion is null) != (record.RollbackPackageId is null)
            || (record.RollbackVersion is null) != (record.RollbackManifestSha256 is null)
            || record.RollbackVersion is not null && !IsVersion(record.RollbackVersion)
            || record.RollbackPackageId is not null && !IsIdentifier(record.RollbackPackageId))
        {
            throw Invalid("INSTALLATION_ACTIVE_RECORD_INVALID");
        }
        RequireSha256(record.ActiveManifestSha256);
        if (record.RollbackManifestSha256 is not null) RequireSha256(record.RollbackManifestSha256);
    }

    public static void ValidateInstalledMcpConfiguration(InstalledMcpConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!string.Equals(configuration.SchemaVersion, AgentAccessInstallationVersion.InstalledMcpSchema, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(configuration.BootstrapCommand)
            || configuration.BootstrapCommand.Length > 1024
            || configuration.BootstrapCommand.Any(char.IsControl)
            || configuration.Arguments is null
            || configuration.Arguments.Count is < 1 or > 16
            || configuration.Arguments.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Any(char.IsControl))
            || !IsIdentifier(configuration.PipeName)
            || !IsIdentifier(configuration.ClientId)
            || !IsIdentifier(configuration.CredentialTarget)
            || configuration.BootstrapCommand.Contains("secret", StringComparison.OrdinalIgnoreCase)
            || configuration.Arguments.Any(value => value.Contains("secret", StringComparison.OrdinalIgnoreCase)))
        {
            throw Invalid("INSTALLATION_MCP_CONFIGURATION_INVALID");
        }
    }

    public static bool IsIdentifier(string? value) => value is { Length: >= 1 }
        && value.Length <= AgentAccessInstallationVersion.MaximumIdentifierLength
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    public static bool IsVersion(string? value) => value is { Length: >= 1 }
        && value.Length <= AgentAccessInstallationVersion.MaximumVersionLength
        && SemVer().IsMatch(value);

    public static bool IsSha256(string? value) => value is { Length: 64 }
        && value.All(char.IsAsciiHexDigit);

    private static void RequireSha256(string? value)
    {
        if (!IsSha256(value)) throw Invalid("INSTALLATION_SHA256_INVALID");
    }

    private static bool IsThumbprint(string value) => value is { Length: >= 40 and <= 128 }
        && value.All(char.IsAsciiHexDigit);

    private static bool TryDecodeBounded(string value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum * 2) return false;
        try
        {
            var bytes = Convert.FromBase64String(value);
            return bytes.Length is > 0 && bytes.Length <= maximum;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static InstallationContractException Invalid(string code) =>
        new(code, "The installation document violates its bounded contract.");

    [GeneratedRegex("^[0-9]+\\.[0-9]+\\.[0-9]+(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemVer();
}
