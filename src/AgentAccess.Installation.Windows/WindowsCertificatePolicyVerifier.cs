using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

internal static class WindowsCertificatePolicyVerifier
{
    internal const string CodeSigningEkuOid = "1.3.6.1.5.5.7.3.3";
    internal const string TimestampingEkuOid = "1.3.6.1.5.5.7.3.8";
    internal const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    internal static ReleaseTrustDecision Verify(
        X509Certificate2 certificate,
        WindowsProductionTrustContext context,
        string expectedSubject,
        IReadOnlyList<string> allowedThumbprints,
        IReadOnlyList<string> requiredEnhancedKeyUsageOids,
        DateTimeOffset verificationTimeUtc,
        X509Certificate2Collection? messageCertificates = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var policy = context.Policy;
        var thumbprint = NormalizeHex(certificate.Thumbprint);
        if (!allowedThumbprints.Any(value => string.Equals(
                NormalizeHex(value),
                thumbprint,
                StringComparison.Ordinal))
            || !string.Equals(
                certificate.Subject,
                expectedSubject,
                StringComparison.OrdinalIgnoreCase))
        {
            return Failed(
                "RELEASE_CERTIFICATE_IDENTITY_REJECTED",
                policy.PolicyId);
        }
        if (verificationTimeUtc < certificate.NotBefore.ToUniversalTime()
            || verificationTimeUtc > certificate.NotAfter.ToUniversalTime())
        {
            return Failed(
                "RELEASE_CERTIFICATE_VALIDITY_REJECTED",
                policy.PolicyId);
        }
        if (!AllowsDigitalSignature(certificate)
            || !HasRequiredEnhancedKeyUsages(
                certificate,
                requiredEnhancedKeyUsageOids))
        {
            return Failed(
                "RELEASE_CERTIFICATE_EKU_REJECTED",
                policy.PolicyId);
        }

        var algorithm = GetPublicKeyAlgorithm(certificate, out var keySize);
        if (algorithm is null
            || !policy.AllowedPublicKeyAlgorithms.Contains(
                algorithm,
                StringComparer.OrdinalIgnoreCase))
        {
            return Failed(
                "RELEASE_CERTIFICATE_ALGORITHM_REJECTED",
                policy.PolicyId);
        }
        var minimumKeySize = string.Equals(
                algorithm,
                "rsa",
                StringComparison.Ordinal)
            ? policy.MinimumRsaKeySizeBits
            : 256;
        if (keySize < minimumKeySize)
        {
            return Failed(
                "RELEASE_CERTIFICATE_KEY_STRENGTH_REJECTED",
                policy.PolicyId);
        }

        try
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.RevocationFlag =
                X509RevocationFlag.ExcludeRoot;
            chain.ChainPolicy.VerificationFlags =
                X509VerificationFlags.NoFlag;
            chain.ChainPolicy.VerificationTime =
                verificationTimeUtc.UtcDateTime;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            foreach (var oid in requiredEnhancedKeyUsageOids)
            {
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid(oid));
            }
            chain.ChainPolicy.ExtraStore.AddRange(
                context.ExtraCertificates);
            if (messageCertificates is not null)
            {
                chain.ChainPolicy.ExtraStore.AddRange(messageCertificates);
            }
            if (context.CustomTrustRoots.Count > 0)
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.AddRange(
                    context.CustomTrustRoots);
            }
            if (!chain.Build(certificate))
            {
                return Failed(
                    "RELEASE_CERTIFICATE_CHAIN_UNTRUSTED",
                    policy.PolicyId);
            }
        }
        catch (CryptographicException)
        {
            return Failed(
                "RELEASE_CERTIFICATE_CHAIN_UNTRUSTED",
                policy.PolicyId);
        }

        return new ReleaseTrustDecision(
            true,
            "RELEASE_CERTIFICATE_TRUSTED",
            policy.PolicyId,
            thumbprint,
            verificationTimeUtc.ToUniversalTime(),
            context.State.HighestRevocationRevision);
    }

    internal static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

    private static bool AllowsDigitalSignature(X509Certificate2 certificate)
    {
        var keyUsage = certificate.Extensions
            .OfType<X509KeyUsageExtension>()
            .SingleOrDefault();
        return keyUsage is null
            || (keyUsage.KeyUsages & X509KeyUsageFlags.DigitalSignature) != 0;
    }

    private static bool HasRequiredEnhancedKeyUsages(
        X509Certificate2 certificate,
        IReadOnlyList<string> requiredOids)
    {
        var enhancedKeyUsage = certificate.Extensions
            .OfType<X509EnhancedKeyUsageExtension>()
            .SingleOrDefault();
        if (enhancedKeyUsage is null)
        {
            return false;
        }
        var present = enhancedKeyUsage.EnhancedKeyUsages
            .Cast<Oid>()
            .Select(value => value.Value)
            .Where(value => value is not null)
            .ToHashSet(StringComparer.Ordinal);
        return requiredOids.All(present.Contains);
    }

    private static string? GetPublicKeyAlgorithm(
        X509Certificate2 certificate,
        out int keySize)
    {
        using var rsa = certificate.GetRSAPublicKey();
        if (rsa is not null)
        {
            keySize = rsa.KeySize;
            return "rsa";
        }
        using var ecdsa = certificate.GetECDsaPublicKey();
        if (ecdsa is not null)
        {
            keySize = ecdsa.KeySize;
            return "ecdsa";
        }
        keySize = 0;
        return null;
    }

    private static ReleaseTrustDecision Failed(string code, string policyId) =>
        new(false, code, policyId);
}
