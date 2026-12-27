using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public static class ReleasePolicyAuthenticator
{
    private const string RsaSha256 = "rsa-sha256";

    public static ReleaseTrustDecision VerifyPolicySignature(
        AuthenticatedProductionSignerPolicy envelope,
        ReleasePolicyAuthority authority)
    {
        ReleaseTrustValidators.ValidateAuthenticatedProductionSignerPolicy(
            envelope);
        ReleaseTrustValidators.ValidateReleasePolicyAuthority(authority);
        if (!string.Equals(
                envelope.AuthorityId,
                authority.AuthorityId,
                StringComparison.Ordinal)
            || envelope.Algorithm != ManifestSignatureAlgorithm.RsaSha256
            || !authority.AllowedSignatureAlgorithms.Contains(
                RsaSha256,
                StringComparer.OrdinalIgnoreCase))
        {
            return Failed(
                "RELEASE_POLICY_AUTHORITY_REJECTED",
                envelope.Policy.PolicyId);
        }

        try
        {
            using var certificate = LoadAuthorityCertificate(
                envelope.AuthorityCertificateBase64,
                authority,
                envelope.SignedAtUtc);
            using var rsa = certificate.GetRSAPublicKey();
            if (rsa is null
                || rsa.KeySize < authority.MinimumRsaKeySizeBits
                || !rsa.VerifyData(
                    ReleaseTrustCanonicalizer
                        .CanonicalizePolicyEnvelopePayload(envelope),
                    Convert.FromBase64String(envelope.SignatureBase64),
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1))
            {
                return Failed(
                    "RELEASE_POLICY_SIGNATURE_INVALID",
                    envelope.Policy.PolicyId);
            }

            return new ReleaseTrustDecision(
                true,
                "RELEASE_POLICY_AUTHENTICATED",
                envelope.Policy.PolicyId,
                NormalizeHex(certificate.Thumbprint));
        }
        catch (Exception ex) when (ex is CryptographicException
            or FormatException
            or ArgumentException)
        {
            return Failed(
                "RELEASE_POLICY_SIGNATURE_INVALID",
                envelope.Policy.PolicyId);
        }
    }

    public static ReleaseTrustDecision VerifyRevocationSignature(
        SignerRevocationRecord record,
        ReleasePolicyAuthority authority)
    {
        ReleaseTrustValidators.ValidateSignerRevocationRecord(record);
        ReleaseTrustValidators.ValidateReleasePolicyAuthority(authority);
        if (!string.Equals(
                record.AuthorityId,
                authority.AuthorityId,
                StringComparison.Ordinal)
            || record.Algorithm != ManifestSignatureAlgorithm.RsaSha256
            || !authority.AllowedSignatureAlgorithms.Contains(
                RsaSha256,
                StringComparer.OrdinalIgnoreCase))
        {
            return Failed(
                "RELEASE_REVOCATION_AUTHORITY_REJECTED",
                "untrusted");
        }

        try
        {
            using var certificate = LoadAuthorityCertificate(
                record.AuthorityCertificateBase64,
                authority,
                record.SignedAtUtc);
            using var rsa = certificate.GetRSAPublicKey();
            if (rsa is null
                || rsa.KeySize < authority.MinimumRsaKeySizeBits
                || !rsa.VerifyData(
                    ReleaseTrustCanonicalizer
                        .CanonicalizeRevocationPayload(record),
                    Convert.FromBase64String(record.SignatureBase64),
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1))
            {
                return Failed(
                    "RELEASE_REVOCATION_SIGNATURE_INVALID",
                    "untrusted");
            }

            return new ReleaseTrustDecision(
                true,
                "RELEASE_REVOCATION_AUTHENTICATED",
                "authenticated",
                NormalizeHex(certificate.Thumbprint),
                RevocationRevision: record.Revision);
        }
        catch (Exception ex) when (ex is CryptographicException
            or FormatException
            or ArgumentException)
        {
            return Failed(
                "RELEASE_REVOCATION_SIGNATURE_INVALID",
                "untrusted");
        }
    }

    public static ReleaseTrustState AcceptPolicy(
        ReleaseTrustState? current,
        AuthenticatedProductionSignerPolicy envelope,
        ReleasePolicyAuthority authority,
        DateTimeOffset now)
    {
        var authentication = VerifyPolicySignature(envelope, authority);
        if (!authentication.Trusted)
        {
            throw Failure(authentication.Code);
        }

        var policy = envelope.Policy;
        EnsurePolicyUsable(policy, authority, policy.MinimumProductVersion, now);
        if (current is null)
        {
            return new ReleaseTrustState(
                AgentAccessReleaseTrustVersion.Schema,
                policy.PolicyId,
                policy.Generation,
                [policy.PolicyId],
                0,
                now.ToUniversalTime());
        }

        ReleaseTrustValidators.ValidateReleaseTrustState(current);
        if (policy.Generation < current.ActivePolicyGeneration)
        {
            throw Failure("RELEASE_POLICY_GENERATION_ROLLBACK");
        }
        if (policy.Generation == current.ActivePolicyGeneration)
        {
            throw Failure(string.Equals(
                    policy.PolicyId,
                    current.ActivePolicyId,
                    StringComparison.Ordinal)
                ? "RELEASE_POLICY_DUPLICATE"
                : "RELEASE_POLICY_GENERATION_CONFLICT");
        }
        if (policy.Generation != checked(current.ActivePolicyGeneration + 1)
            || !policy.PreviousPolicyIds.Contains(
                current.ActivePolicyId,
                StringComparer.Ordinal))
        {
            throw Failure("RELEASE_POLICY_LINEAGE_INVALID");
        }

        var accepted = current.AcceptedPolicyIds
            .Append(policy.PolicyId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (accepted.Length > AgentAccessReleaseTrustVersion.MaximumPolicyGenerations)
        {
            throw Failure("RELEASE_POLICY_HISTORY_LIMIT");
        }

        return new ReleaseTrustState(
            AgentAccessReleaseTrustVersion.Schema,
            policy.PolicyId,
            policy.Generation,
            accepted,
            current.HighestRevocationRevision,
            now.ToUniversalTime());
    }

    public static ReleaseTrustState AcceptRevocation(
        ReleaseTrustState current,
        SignerRevocationRecord record,
        ReleasePolicyAuthority authority,
        DateTimeOffset now)
    {
        ReleaseTrustValidators.ValidateReleaseTrustState(current);
        var authentication = VerifyRevocationSignature(record, authority);
        if (!authentication.Trusted)
        {
            throw Failure(authentication.Code);
        }
        if (record.Revision < current.HighestRevocationRevision
            || record.Revision < authority.MinimumRevocationRevision)
        {
            throw Failure("RELEASE_REVOCATION_REVISION_ROLLBACK");
        }
        if (record.Revision == current.HighestRevocationRevision)
        {
            throw Failure("RELEASE_REVOCATION_DUPLICATE");
        }

        return current with
        {
            HighestRevocationRevision = record.Revision,
            UpdatedAtUtc = now.ToUniversalTime()
        };
    }

    public static ReleaseTrustDecision EvaluateActivePolicy(
        ReleaseTrustState state,
        AuthenticatedProductionSignerPolicy envelope,
        ReleasePolicyAuthority authority,
        string productVersion,
        DateTimeOffset now)
    {
        ReleaseTrustValidators.ValidateReleaseTrustState(state);
        var authentication = VerifyPolicySignature(envelope, authority);
        if (!authentication.Trusted)
        {
            return authentication;
        }
        if (envelope.Policy.Generation < authority.MinimumPolicyGeneration
            || envelope.Policy.Generation < state.ActivePolicyGeneration)
        {
            return Failed(
                "RELEASE_POLICY_GENERATION_ROLLBACK",
                envelope.Policy.PolicyId);
        }
        if (envelope.Policy.Generation != state.ActivePolicyGeneration
            || !string.Equals(
                envelope.Policy.PolicyId,
                state.ActivePolicyId,
                StringComparison.Ordinal)
            || !state.AcceptedPolicyIds.Contains(
                envelope.Policy.PolicyId,
                StringComparer.Ordinal))
        {
            return Failed(
                "RELEASE_POLICY_ACTIVE_MISMATCH",
                envelope.Policy.PolicyId);
        }

        try
        {
            EnsurePolicyUsable(
                envelope.Policy,
                authority,
                productVersion,
                now);
        }
        catch (InstallationContractException ex)
        {
            return Failed(ex.ErrorCode, envelope.Policy.PolicyId);
        }

        return new ReleaseTrustDecision(
            true,
            "RELEASE_POLICY_ACTIVE",
            envelope.Policy.PolicyId,
            authentication.SignerThumbprint,
            RevocationRevision: state.HighestRevocationRevision);
    }

    public static ReleaseTrustDecision EvaluateEmergencyRevocation(
        ReleaseTrustState state,
        SignerRevocationRecord? record,
        ReleasePolicyAuthority authority,
        string policyId,
        string signerThumbprint,
        DateTimeOffset now)
    {
        ReleaseTrustValidators.ValidateReleaseTrustState(state);
        if (record is null)
        {
            return state.HighestRevocationRevision == 0
                && authority.MinimumRevocationRevision == 0
                ? new ReleaseTrustDecision(
                    true,
                    "RELEASE_SIGNER_NOT_EMERGENCY_REVOKED",
                    policyId,
                    NormalizeHex(signerThumbprint),
                    RevocationRevision: 0)
                : Failed("RELEASE_REVOCATION_RECORD_REQUIRED", policyId);
        }

        var authentication = VerifyRevocationSignature(record, authority);
        if (!authentication.Trusted)
        {
            return Failed(authentication.Code, policyId);
        }
        if (record.Revision < state.HighestRevocationRevision
            || record.Revision < authority.MinimumRevocationRevision)
        {
            return Failed("RELEASE_REVOCATION_REVISION_ROLLBACK", policyId);
        }
        if (record.Revision != state.HighestRevocationRevision)
        {
            return Failed("RELEASE_REVOCATION_STATE_MISMATCH", policyId);
        }

        var normalizedThumbprint = NormalizeHex(signerThumbprint);
        if (record.EffectiveAtUtc <= now
            && (record.RevokedPolicyIds.Contains(
                    policyId,
                    StringComparer.Ordinal)
                || record.RevokedCertificateThumbprints.Any(value =>
                    string.Equals(
                        NormalizeHex(value),
                        normalizedThumbprint,
                        StringComparison.Ordinal))))
        {
            return Failed("RELEASE_SIGNER_EMERGENCY_REVOKED", policyId);
        }

        return new ReleaseTrustDecision(
            true,
            "RELEASE_SIGNER_NOT_EMERGENCY_REVOKED",
            policyId,
            normalizedThumbprint,
            RevocationRevision: record.Revision);
    }

    private static void EnsurePolicyUsable(
        ProductionSignerPolicy policy,
        ReleasePolicyAuthority authority,
        string productVersion,
        DateTimeOffset now)
    {
        if (policy.Generation < authority.MinimumPolicyGeneration)
        {
            throw Failure("RELEASE_POLICY_GENERATION_ROLLBACK");
        }
        if (policy.EffectiveAtUtc > now)
        {
            throw Failure("RELEASE_POLICY_NOT_YET_EFFECTIVE");
        }
        if (policy.RetiresAtUtc is not null && policy.RetiresAtUtc <= now)
        {
            throw Failure("RELEASE_POLICY_RETIRED");
        }
        if (SemanticVersion.Compare(
                productVersion,
                policy.MinimumProductVersion) < 0)
        {
            throw Failure("RELEASE_POLICY_PRODUCT_VERSION_REJECTED");
        }
    }

    private static X509Certificate2 LoadAuthorityCertificate(
        string encodedCertificate,
        ReleasePolicyAuthority authority,
        DateTimeOffset signedAtUtc)
    {
        var certificate = X509CertificateLoader.LoadCertificate(
            Convert.FromBase64String(encodedCertificate));
        var thumbprint = NormalizeHex(certificate.Thumbprint);
        if (!authority.AllowedCertificateThumbprints.Any(value =>
                string.Equals(
                    NormalizeHex(value),
                    thumbprint,
                    StringComparison.Ordinal))
            || !string.Equals(
                certificate.Subject,
                authority.AuthoritySubject,
                StringComparison.OrdinalIgnoreCase)
            || signedAtUtc < certificate.NotBefore.ToUniversalTime()
            || signedAtUtc > certificate.NotAfter.ToUniversalTime()
            || !AllowsDigitalSignature(certificate))
        {
            certificate.Dispose();
            throw new CryptographicException(
                "The release authority certificate was rejected.");
        }

        return certificate;
    }

    private static bool AllowsDigitalSignature(X509Certificate2 certificate)
    {
        var keyUsage = certificate.Extensions
            .OfType<X509KeyUsageExtension>()
            .SingleOrDefault();
        return keyUsage is null
            || (keyUsage.KeyUsages & X509KeyUsageFlags.DigitalSignature) != 0;
    }

    private static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

    private static ReleaseTrustDecision Failed(string code, string policyId) =>
        new(false, code, policyId);

    private static InstallationContractException Failure(string code) =>
        new(code, "The authenticated release policy failed closed.");
}
