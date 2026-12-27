using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public sealed class PackageVerifier
{
    public const string ManifestFileName = "release.manifest.json";
    public const string SignatureFileName = "release.manifest.sig.json";

    private readonly IManifestSignatureVerifier _signatureVerifier;
    private readonly IAuthenticodeVerifier _authenticodeVerifier;
    private readonly PackageArchitecture _expectedArchitecture;

    public PackageVerifier(
        IManifestSignatureVerifier signatureVerifier,
        IAuthenticodeVerifier authenticodeVerifier,
        PackageArchitecture expectedArchitecture = PackageArchitecture.X64)
    {
        _signatureVerifier = signatureVerifier
            ?? throw new ArgumentNullException(nameof(signatureVerifier));
        _authenticodeVerifier = authenticodeVerifier
            ?? throw new ArgumentNullException(nameof(authenticodeVerifier));
        if (!Enum.IsDefined(expectedArchitecture))
        {
            throw new ArgumentOutOfRangeException(nameof(expectedArchitecture));
        }
        _expectedArchitecture = expectedArchitecture;
    }

    public async Task<VerifiedReleasePackage> VerifyAsync(
        string packageRoot,
        SignerPolicy signerPolicy,
        CancellationToken cancellationToken = default)
    {
        InstallationValidators.ValidateSignerPolicy(signerPolicy);
        var root = Path.GetFullPath(packageRoot);
        InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
            root,
            root,
            requireExists: true);

        var manifestPath = Path.Combine(root, ManifestFileName);
        var signaturePath = Path.Combine(root, SignatureFileName);
        InstallationFileSafety.EnsurePathWithoutReparsePoints(
            manifestPath,
            root,
            requireExists: true);
        InstallationFileSafety.EnsurePathWithoutReparsePoints(
            signaturePath,
            root,
            requireExists: true);
        var manifestBytes = await InstallationFileSafety.ReadBoundedAsync(
            manifestPath,
            AgentAccessInstallationVersion.MaximumManifestBytes,
            cancellationToken).ConfigureAwait(false);
        var signatureBytes = await InstallationFileSafety.ReadBoundedAsync(
            signaturePath,
            256 * 1024,
            cancellationToken).ConfigureAwait(false);
        var manifest = InstallationJson.Deserialize<ReleaseManifest>(manifestBytes);
        var envelope = InstallationJson.Deserialize<ManifestSignatureEnvelope>(signatureBytes);
        InstallationValidators.ValidateManifest(manifest);
        InstallationValidators.ValidateSignatureEnvelope(envelope);
        if (!string.Equals(
                manifest.SignerPolicyId,
                signerPolicy.PolicyId,
                StringComparison.Ordinal)
            || !string.Equals(
                envelope.PolicyId,
                signerPolicy.PolicyId,
                StringComparison.Ordinal))
        {
            throw Failure("INSTALLATION_SIGNER_POLICY_MISMATCH");
        }

        var canonical = ManifestCanonicalizer.Canonicalize(manifest);
        var manifestSha256 = ManifestCanonicalizer.Sha256(manifest);
        if (!string.Equals(
                envelope.ManifestSha256,
                manifestSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw Failure("INSTALLATION_MANIFEST_HASH_MISMATCH");
        }

        var signature = await _signatureVerifier.VerifyAsync(
            canonical,
            envelope,
            signerPolicy,
            cancellationToken).ConfigureAwait(false);
        if (!signature.Trusted
            || !string.Equals(signature.PolicyId, signerPolicy.PolicyId, StringComparison.Ordinal))
        {
            throw Failure(signature.ErrorCode ?? "INSTALLATION_MANIFEST_SIGNATURE_UNTRUSTED");
        }
        if (manifest.Architecture != _expectedArchitecture)
        {
            throw Failure("INSTALLATION_ARCHITECTURE_MISMATCH");
        }
        if (SemanticVersion.Compare(
                manifest.ProductVersion,
                signerPolicy.MinimumProductVersion) < 0)
        {
            throw Failure("INSTALLATION_PRODUCT_VERSION_BELOW_POLICY_MINIMUM");
        }
        ReleaseTrustDecision? evaluatedReleaseTrust = null;
        if (_authenticodeVerifier is IReleaseTrustPolicyEvaluator evaluator)
        {
            evaluatedReleaseTrust = evaluator.EvaluatePolicy(
                manifest.ProductVersion);
            if (!evaluatedReleaseTrust.Trusted)
            {
                throw Failure(evaluatedReleaseTrust.Code);
            }
        }

        var actualFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(
            root,
            "*",
            SearchOption.AllDirectories))
        {
            InstallationFileSafety.EnsurePathWithoutReparsePoints(
                path,
                root,
                requireExists: true);
            var key = InstallationPathPolicy.ComparisonKey(
                Path.GetRelativePath(root, path));
            if (!actualFiles.TryAdd(key, path))
            {
                throw Failure("INSTALLATION_FILE_COLLISION");
            }
        }
        var verified = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? timestampSignerIdentity = null;
        DateTimeOffset? trustedSigningTimeUtc = null;
        ReleaseTrustDecision? releaseTrust =
            evaluatedReleaseTrust ?? signature.ReleaseTrust;
        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalized = InstallationPathPolicy.NormalizeManifestPath(file.Path);
            var key = InstallationPathPolicy.ComparisonKey(normalized);
            if (!actualFiles.TryGetValue(key, out var path))
            {
                throw Failure("INSTALLATION_DECLARED_FILE_MISSING");
            }

            InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
                Path.GetDirectoryName(path)!,
                root,
                requireExists: true);
            var info = new FileInfo(path);
            if (info.Length != file.Size)
            {
                throw Failure("INSTALLATION_FILE_SIZE_MISMATCH");
            }

            var hash = await InstallationFileSafety.Sha256Async(
                path,
                cancellationToken).ConfigureAwait(false);
            if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw Failure("INSTALLATION_FILE_HASH_MISMATCH");
            }

            if (file.AuthenticodeRequired
                || signerPolicy.AuthenticodeRequiredRoles.Contains(file.Role))
            {
                var trust = await _authenticodeVerifier.VerifyAsync(
                    path,
                    signerPolicy,
                    file.Role,
                    cancellationToken).ConfigureAwait(false);
                if (!trust.Trusted)
                {
                    throw Failure(trust.ErrorCode ?? "INSTALLATION_AUTHENTICODE_UNTRUSTED");
                }
                if (!string.Equals(
                        signature.SignerIdentity,
                        trust.SignerIdentity,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw Failure("INSTALLATION_MIXED_SIGNER_REJECTED");
                }
                if (trust.Timestamped)
                {
                    if (string.IsNullOrWhiteSpace(
                            trust.TimestampSignerIdentity)
                        || trust.TrustedSigningTimeUtc is null)
                    {
                        throw Failure(
                            "INSTALLATION_AUTHENTICODE_TIMESTAMP_INVALID");
                    }
                    if (timestampSignerIdentity is not null
                        && !string.Equals(
                            timestampSignerIdentity,
                            trust.TimestampSignerIdentity,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw Failure(
                            "INSTALLATION_MIXED_TIMESTAMP_SIGNER_REJECTED");
                    }
                    timestampSignerIdentity ??=
                        trust.TimestampSignerIdentity;
                    trustedSigningTimeUtc = trustedSigningTimeUtc is null
                        || trust.TrustedSigningTimeUtc > trustedSigningTimeUtc
                        ? trust.TrustedSigningTimeUtc
                        : trustedSigningTimeUtc;
                }
                if (trust.ReleaseTrust is not null)
                {
                    if (!trust.ReleaseTrust.Trusted)
                    {
                        throw Failure(trust.ReleaseTrust.Code);
                    }
                    releaseTrust = trust.ReleaseTrust;
                }
            }

            verified[normalized] = path;
        }

        var allowedMetadata = new HashSet<string>(StringComparer.Ordinal)
        {
            InstallationPathPolicy.ComparisonKey(ManifestFileName),
            InstallationPathPolicy.ComparisonKey(SignatureFileName)
        };
        foreach (var item in actualFiles)
        {
            if (!verified.ContainsKey(
                    InstallationPathPolicy.NormalizeManifestPath(
                        Path.GetRelativePath(root, item.Value)))
                && !allowedMetadata.Contains(item.Key))
            {
                throw Failure("INSTALLATION_UNEXPECTED_FILE");
            }
        }

        return new VerifiedReleasePackage(
            root,
            manifest,
            envelope,
            manifestSha256,
            verified,
            signature.SignerIdentity,
            timestampSignerIdentity,
            trustedSigningTimeUtc,
            releaseTrust);
    }

    private static InstallationContractException Failure(string code) =>
        new(code, "The release package failed verification.");
}
