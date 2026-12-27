using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public sealed record InstallationLayout(
    string ProductRoot,
    string StateRoot,
    string BootstrapRoot,
    string VersionsRoot,
    string ManifestsRoot,
    string StagingRoot,
    string RecoveryRoot,
    string ActiveRecordPath,
    string SetupLockPath)
{
    public static InstallationLayout Create(string productRoot, string stateRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
        var product = Path.GetFullPath(productRoot);
        var state = Path.GetFullPath(stateRoot);
        if (string.Equals(product, state, StringComparison.OrdinalIgnoreCase)
            || IsWithin(product, state)
            || IsWithin(state, product))
        {
            throw new InstallationContractException(
                "INSTALLATION_ROOTS_OVERLAP",
                "Product and mutable state roots must be separate.");
        }

        return new InstallationLayout(
            product,
            state,
            Path.Combine(product, "bootstrap"),
            Path.Combine(product, "versions"),
            Path.Combine(product, "manifests"),
            Path.Combine(product, "staging"),
            Path.Combine(state, "recovery"),
            Path.Combine(product, "active.json"),
            Path.Combine(product, "setup.lock"));
    }

    public string VersionRoot(string version) =>
        Path.Combine(VersionsRoot, ValidateLeaf(version));

    public string StageRoot(string packageId, string transactionId) =>
        Path.Combine(
            StagingRoot,
            $"{ValidateLeaf(packageId)}.{ValidateLeaf(transactionId)}");

    public static bool IsWithin(string candidate, string root)
    {
        var normalizedCandidate = Path.GetFullPath(candidate)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var normalizedRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(
            normalizedRoot,
            StringComparison.OrdinalIgnoreCase);
    }

    private static string ValidateLeaf(string value)
    {
        if (!InstallationValidators.IsIdentifier(value)
            && !InstallationValidators.IsVersion(value))
        {
            throw new InstallationContractException(
                "INSTALLATION_PATH_INVALID",
                "The installation path segment is invalid.");
        }

        return value;
    }
}

public static class InstallationExecutionBoundary
{
    public static bool IsExternalToProductRoot(
        string productRoot,
        string? processPath)
    {
        var root = InstallationFileSafety.NormalizeAbsoluteRoot(
            productRoot,
            nameof(productRoot));
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return false;
        }
        var executable = Path.GetFullPath(processPath);
        return !string.Equals(
                executable,
                root,
                StringComparison.OrdinalIgnoreCase)
            && !InstallationLayout.IsWithin(executable, root);
    }
}

public sealed record ManifestSignatureResult(
    bool Trusted,
    string PolicyId,
    string SignerIdentity,
    string? ErrorCode = null,
    ReleaseTrustDecision? ReleaseTrust = null);

public sealed record AuthenticodeResult(
    bool Trusted,
    string SignerIdentity,
    bool Timestamped,
    string? ErrorCode = null,
    string? TimestampSignerIdentity = null,
    DateTimeOffset? TrustedSigningTimeUtc = null,
    ReleaseTrustDecision? ReleaseTrust = null);

public sealed record InstallationHealthResult(
    bool Healthy,
    string Code,
    string Message);

public sealed record VerifiedReleasePackage(
    string Root,
    ReleaseManifest Manifest,
    ManifestSignatureEnvelope Signature,
    string ManifestSha256,
    IReadOnlyDictionary<string, string> Files,
    string SignerIdentity,
    string? TimestampSignerIdentity = null,
    DateTimeOffset? TrustedSigningTimeUtc = null,
    ReleaseTrustDecision? ReleaseTrust = null);

public interface IManifestSignatureVerifier
{
    Task<ManifestSignatureResult> VerifyAsync(
        ReadOnlyMemory<byte> canonicalManifest,
        ManifestSignatureEnvelope envelope,
        SignerPolicy policy,
        CancellationToken cancellationToken = default);
}

public interface IAuthenticodeVerifier
{
    Task<AuthenticodeResult> VerifyAsync(
        string filePath,
        SignerPolicy policy,
        PackageFileRole role,
        CancellationToken cancellationToken = default);
}

public interface IReleaseTrustPolicyEvaluator
{
    ReleaseTrustDecision EvaluatePolicy(string productVersion);
}

public interface IInstallHealthProbe
{
    Task<InstallationHealthResult> ProbeAsync(
        string versionRoot,
        ReleaseManifest manifest,
        CancellationToken cancellationToken = default);
}

public interface IShortcutService
{
    Task CreateAsync(
        string bootstrapPath,
        CancellationToken cancellationToken = default);

    Task RemoveAsync(CancellationToken cancellationToken = default);
}

public interface IOwnedProcessController
{
    Task StopAllAsync(CancellationToken cancellationToken = default);
}
