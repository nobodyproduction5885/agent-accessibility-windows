using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed class WindowsManifestSignatureVerifier :
    AgentAccess.Installation.IManifestSignatureVerifier
{
    private readonly WindowsProductionTrustContext? _productionContext;
    private readonly WindowsRevocationVerifier _revocationVerifier;
    private readonly WindowsTimestampVerifier _timestampVerifier;

    public WindowsManifestSignatureVerifier(
        WindowsProductionTrustContext? productionContext = null,
        WindowsRevocationVerifier? revocationVerifier = null,
        WindowsTimestampVerifier? timestampVerifier = null)
    {
        _productionContext = productionContext;
        _revocationVerifier = revocationVerifier
            ?? new WindowsRevocationVerifier();
        _timestampVerifier = timestampVerifier
            ?? new WindowsTimestampVerifier(_revocationVerifier);
    }

    public async Task<AgentAccess.Installation.ManifestSignatureResult> VerifyAsync(
        ReadOnlyMemory<byte> canonicalManifest,
        ManifestSignatureEnvelope envelope,
        SignerPolicy policy,
        CancellationToken cancellationToken = default)
    {
        InstallationValidators.ValidateSignatureEnvelope(envelope);
        InstallationValidators.ValidateSignerPolicy(policy);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var certificateBytes = Convert.FromBase64String(
                envelope.SignerCertificateBase64);
            using var certificate = X509CertificateLoader.LoadCertificate(
                certificateBytes);
            var thumbprint = NormalizeHex(certificate.Thumbprint);
            var signatureBytes = Convert.FromBase64String(
                envelope.SignatureBase64);
            if (!policy.AllowedCertificateThumbprints.Any(value =>
                    string.Equals(
                        NormalizeHex(value),
                        thumbprint,
                        StringComparison.Ordinal))
                || !string.Equals(
                    certificate.Subject,
                    policy.PublisherSubject,
                    StringComparison.OrdinalIgnoreCase)
                || policy.Profile != SigningProfile.Production
                    && (DateTimeOffset.UtcNow
                            < certificate.NotBefore.ToUniversalTime()
                        || DateTimeOffset.UtcNow
                            > certificate.NotAfter.ToUniversalTime())
                || !policy.AllowedSignatureAlgorithms.Contains(
                    "rsa-sha256",
                    StringComparer.OrdinalIgnoreCase)
                || envelope.Algorithm != ManifestSignatureAlgorithm.RsaSha256)
            {
                return Failed(
                    policy,
                    "INSTALLATION_MANIFEST_SIGNER_REJECTED");
            }

            using var rsa = certificate.GetRSAPublicKey();
            if (rsa is null
                || !rsa.VerifyData(
                    canonicalManifest.Span,
                    signatureBytes,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1))
            {
                return Failed(
                    policy,
                    "INSTALLATION_MANIFEST_SIGNATURE_INVALID");
            }

            if (policy.Profile == SigningProfile.Production)
            {
                return await VerifyProductionAsync(
                    certificate,
                    thumbprint,
                    signatureBytes,
                    envelope,
                    policy,
                    cancellationToken).ConfigureAwait(false);
            }

            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = policy.RequireOnlineRevocation
                ? X509RevocationMode.Online
                : X509RevocationMode.NoCheck;
            chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
            chain.ChainPolicy.VerificationFlags = policy.Profile == SigningProfile.Development
                ? X509VerificationFlags.AllowUnknownCertificateAuthority
                : X509VerificationFlags.NoFlag;
            if (!chain.Build(certificate)
                && policy.Profile == SigningProfile.Production)
            {
                return Failed(
                    policy,
                    "INSTALLATION_MANIFEST_CHAIN_UNTRUSTED");
            }

            return new AgentAccess.Installation.ManifestSignatureResult(
                true,
                policy.PolicyId,
                thumbprint);
        }
        catch (Exception ex) when (ex is CryptographicException
            or FormatException
            or ArgumentException)
        {
            return Failed(
                policy,
                "INSTALLATION_MANIFEST_SIGNATURE_INVALID");
        }
    }

    private async Task<AgentAccess.Installation.ManifestSignatureResult>
        VerifyProductionAsync(
            X509Certificate2 certificate,
            string thumbprint,
            byte[] signatureBytes,
            ManifestSignatureEnvelope envelope,
            SignerPolicy installationPolicy,
            CancellationToken cancellationToken)
    {
        var context = _productionContext;
        if (context is null
            || !installationPolicy.RequireTimestamp
            || !installationPolicy.RequireOnlineRevocation
            || !string.Equals(
                installationPolicy.PolicyId,
                context.Policy.PolicyId,
                StringComparison.Ordinal)
            || !string.Equals(
                installationPolicy.PublisherSubject,
                context.Policy.PublisherSubject,
                StringComparison.OrdinalIgnoreCase))
        {
            return Failed(
                installationPolicy,
                "INSTALLATION_PRODUCTION_POLICY_REQUIRED");
        }

        var policyDecision = context.EvaluatePolicy(
            AgentAccessInstallationVersion.ProductVersion);
        if (!policyDecision.Trusted)
        {
            return Failed(installationPolicy, policyDecision.Code);
        }

        var timestamp = await _timestampVerifier
            .VerifyDetachedRfc3161SignatureAsync(
                signatureBytes,
                envelope.TimestampTokenBase64,
                context,
                cancellationToken).ConfigureAwait(false);
        if (!timestamp.Trusted || timestamp.TimestampUtc is null)
        {
            return Failed(installationPolicy, timestamp.Code);
        }

        var certificateDecision = WindowsCertificatePolicyVerifier.Verify(
            certificate,
            context,
            context.Policy.PublisherSubject,
            context.Policy.AllowedCertificateThumbprints,
            context.Policy.RequiredEnhancedKeyUsageOids,
            timestamp.TimestampUtc.Value);
        if (!certificateDecision.Trusted)
        {
            return Failed(installationPolicy, certificateDecision.Code);
        }
        var emergency = context.EvaluateEmergencyRevocation(thumbprint);
        if (!emergency.Trusted)
        {
            return Failed(installationPolicy, emergency.Code);
        }
        var revocation = await _revocationVerifier.VerifyAsync(
            certificate,
            context,
            WindowsCertificatePolicyVerifier.CodeSigningEkuOid,
            cancellationToken: cancellationToken,
            verificationTimeUtc: timestamp.TimestampUtc.Value)
            .ConfigureAwait(false);
        if (!revocation.Trusted)
        {
            return Failed(installationPolicy, revocation.Code);
        }

        return new AgentAccess.Installation.ManifestSignatureResult(
            true,
            installationPolicy.PolicyId,
            thumbprint,
            ReleaseTrust: new ReleaseTrustDecision(
                true,
                "RELEASE_MANIFEST_TRUSTED",
                context.Policy.PolicyId,
                thumbprint,
                timestamp.TimestampUtc,
                context.State.HighestRevocationRevision));
    }

    private static AgentAccess.Installation.ManifestSignatureResult Failed(
        SignerPolicy policy,
        string code) => new(false, policy.PolicyId, policy.PolicyId, code);

    private static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
}
