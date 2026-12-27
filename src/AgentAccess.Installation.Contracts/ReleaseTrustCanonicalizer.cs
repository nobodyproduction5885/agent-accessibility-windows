using System.Security.Cryptography;
using System.Text.Json;

namespace AgentAccess.Installation.Contracts;

public static class ReleaseTrustCanonicalizer
{
    public static byte[] Canonicalize(ProductionSignerPolicy policy)
    {
        ReleaseTrustValidators.ValidateProductionSignerPolicy(policy);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("schemaVersion", policy.SchemaVersion);
        writer.WriteString("policyId", policy.PolicyId);
        writer.WriteNumber("generation", policy.Generation);
        writer.WriteString("publisherSubject", policy.PublisherSubject);
        WriteSortedStrings(
            writer,
            "allowedCertificateThumbprints",
            policy.AllowedCertificateThumbprints.Select(value =>
                value.ToUpperInvariant()));
        WriteSortedStrings(
            writer,
            "requiredEnhancedKeyUsageOids",
            policy.RequiredEnhancedKeyUsageOids);
        WriteSortedStrings(
            writer,
            "allowedPublicKeyAlgorithms",
            policy.AllowedPublicKeyAlgorithms.Select(value =>
                value.ToLowerInvariant()));
        WriteSortedStrings(
            writer,
            "allowedDigestAlgorithms",
            policy.AllowedDigestAlgorithms.Select(value =>
                value.ToLowerInvariant()));
        writer.WriteNumber(
            "minimumRsaKeySizeBits",
            policy.MinimumRsaKeySizeBits);
        writer.WritePropertyName("timestamp");
        writer.WriteStartObject();
        writer.WriteBoolean("required", policy.Timestamp.Required);
        WriteSortedStrings(
            writer,
            "allowedAuthoritySubjects",
            policy.Timestamp.AllowedAuthoritySubjects,
            StringComparer.OrdinalIgnoreCase);
        WriteSortedStrings(
            writer,
            "allowedAuthorityThumbprints",
            policy.Timestamp.AllowedAuthorityThumbprints.Select(value =>
                value.ToUpperInvariant()));
        writer.WriteNumber(
            "maximumFutureSkewSeconds",
            policy.Timestamp.MaximumFutureSkewSeconds);
        writer.WriteNumber("maximumAgeDays", policy.Timestamp.MaximumAgeDays);
        writer.WriteEndObject();
        writer.WritePropertyName("revocation");
        writer.WriteStartObject();
        writer.WriteBoolean("required", policy.Revocation.Required);
        writer.WriteNumber("timeoutSeconds", policy.Revocation.TimeoutSeconds);
        writer.WriteBoolean(
            "allowFreshCachedResult",
            policy.Revocation.AllowFreshCachedResult);
        writer.WriteNumber(
            "maximumCacheAgeHours",
            policy.Revocation.MaximumCacheAgeHours);
        writer.WriteString(
            "networkFailureBehavior",
            JsonNamingPolicy.CamelCase.ConvertName(
                policy.Revocation.NetworkFailureBehavior.ToString()));
        writer.WriteEndObject();
        writer.WriteString("effectiveAtUtc", policy.EffectiveAtUtc.ToUniversalTime());
        if (policy.RetiresAtUtc is null)
        {
            writer.WriteNull("retiresAtUtc");
        }
        else
        {
            writer.WriteString(
                "retiresAtUtc",
                policy.RetiresAtUtc.Value.ToUniversalTime());
        }
        WriteSortedStrings(writer, "previousPolicyIds", policy.PreviousPolicyIds);
        writer.WriteString("minimumProductVersion", policy.MinimumProductVersion);
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] CanonicalizePolicyEnvelopePayload(
        AuthenticatedProductionSignerPolicy envelope)
    {
        ReleaseTrustValidators.ValidateAuthenticatedProductionSignerPolicy(
            envelope);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("schemaVersion", envelope.SchemaVersion);
        writer.WriteString("authorityId", envelope.AuthorityId);
        writer.WritePropertyName("policy");
        writer.WriteRawValue(Canonicalize(envelope.Policy));
        writer.WriteString(
            "algorithm",
            JsonNamingPolicy.CamelCase.ConvertName(
                envelope.Algorithm.ToString()));
        writer.WriteString(
            "authorityCertificateBase64",
            envelope.AuthorityCertificateBase64);
        writer.WriteString(
            "signedAtUtc",
            envelope.SignedAtUtc.ToUniversalTime());
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] Canonicalize(ReleasePromotionRecord record)
    {
        ReleaseTrustValidators.ValidatePromotionRecord(record);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("schemaVersion", record.SchemaVersion);
        writer.WriteString(
            "state",
            JsonNamingPolicy.CamelCase.ConvertName(record.State.ToString()));
        writer.WriteString(
            "sourceCommitSha",
            record.SourceCommitSha.ToLowerInvariant());
        writer.WriteBoolean("sourceTreeClean", record.SourceTreeClean);
        writer.WriteNumber("branchAheadCount", record.BranchAheadCount);
        writer.WriteNumber("branchBehindCount", record.BranchBehindCount);
        writer.WriteString("productVersion", record.ProductVersion);
        writer.WriteString(
            "architecture",
            JsonNamingPolicy.CamelCase.ConvertName(
                record.Architecture.ToString()));
        writer.WriteString("packageId", record.PackageId);
        writer.WriteString(
            "archiveSha256",
            record.ArchiveSha256.ToLowerInvariant());
        writer.WriteString(
            "manifestSha256",
            record.ManifestSha256.ToLowerInvariant());
        writer.WriteString(
            "sbomSha256",
            record.SbomSha256.ToLowerInvariant());
        writer.WriteString(
            "provenanceSha256",
            record.ProvenanceSha256.ToLowerInvariant());
        writer.WriteString(
            "signerProfile",
            JsonNamingPolicy.CamelCase.ConvertName(
                record.SignerProfile.ToString()));
        writer.WriteString("signerPolicyId", record.SignerPolicyId);
        writer.WriteString(
            "signerCertificateThumbprint",
            record.SignerCertificateThumbprint.ToUpperInvariant());
        if (record.TimestampSignerCertificateThumbprint is null)
        {
            writer.WriteNull("timestampSignerCertificateThumbprint");
        }
        else
        {
            writer.WriteString(
                "timestampSignerCertificateThumbprint",
                record.TimestampSignerCertificateThumbprint.ToUpperInvariant());
        }
        if (record.TimestampUtc is null)
        {
            writer.WriteNull("timestampUtc");
        }
        else
        {
            writer.WriteString(
                "timestampUtc",
                record.TimestampUtc.Value.ToUniversalTime());
        }
        writer.WriteNumber("compatibilityVersion", record.CompatibilityVersion);
        writer.WriteNumber("stateMigrationVersion", record.StateMigrationVersion);
        writer.WriteString("minimumRollbackVersion", record.MinimumRollbackVersion);
        writer.WritePropertyName("checks");
        writer.WriteStartArray();
        foreach (var check in record.Checks.OrderBy(
            value => value.Name,
            StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("name", check.Name);
            writer.WriteBoolean("passed", check.Passed);
            if (check.EvidenceSha256 is null)
            {
                writer.WriteNull("evidenceSha256");
            }
            else
            {
                writer.WriteString(
                    "evidenceSha256",
                    check.EvidenceSha256.ToLowerInvariant());
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        WriteSortedStrings(
            writer,
            "knownLimitations",
            record.KnownLimitations);
        if (record.OwnerApprovalReference is null)
        {
            writer.WriteNull("ownerApprovalReference");
        }
        else
        {
            writer.WriteString(
                "ownerApprovalReference",
                record.OwnerApprovalReference);
        }
        writer.WriteString(
            "createdAtUtc",
            record.CreatedAtUtc.ToUniversalTime());
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] Canonicalize(ReleaseProvenanceRecord record)
    {
        ReleaseTrustValidators.ValidateProvenanceRecord(record);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("schemaVersion", record.SchemaVersion);
        writer.WriteString("builderId", record.BuilderId);
        writer.WriteString(
            "sourceCommitSha",
            record.SourceCommitSha.ToLowerInvariant());
        writer.WriteBoolean("sourceTreeClean", record.SourceTreeClean);
        writer.WriteNumber("branchAheadCount", record.BranchAheadCount);
        writer.WriteNumber("branchBehindCount", record.BranchBehindCount);
        writer.WriteString("productVersion", record.ProductVersion);
        writer.WriteString(
            "architecture",
            JsonNamingPolicy.CamelCase.ConvertName(
                record.Architecture.ToString()));
        writer.WriteString("packageId", record.PackageId);
        writer.WriteString(
            "manifestSha256",
            record.ManifestSha256.ToLowerInvariant());
        writer.WriteString(
            "sbomSha256",
            record.SbomSha256.ToLowerInvariant());
        writer.WriteString(
            "signerProfile",
            JsonNamingPolicy.CamelCase.ConvertName(
                record.SignerProfile.ToString()));
        writer.WriteString("signerPolicyId", record.SignerPolicyId);
        writer.WriteString(
            "signerCertificateThumbprint",
            record.SignerCertificateThumbprint.ToUpperInvariant());
        if (record.TimestampSignerCertificateThumbprint is null)
        {
            writer.WriteNull("timestampSignerCertificateThumbprint");
        }
        else
        {
            writer.WriteString(
                "timestampSignerCertificateThumbprint",
                record.TimestampSignerCertificateThumbprint.ToUpperInvariant());
        }
        if (record.TimestampUtc is null)
        {
            writer.WriteNull("timestampUtc");
        }
        else
        {
            writer.WriteString(
                "timestampUtc",
                record.TimestampUtc.Value.ToUniversalTime());
        }
        writer.WriteNumber("compatibilityVersion", record.CompatibilityVersion);
        writer.WriteNumber("stateMigrationVersion", record.StateMigrationVersion);
        writer.WriteString("minimumRollbackVersion", record.MinimumRollbackVersion);
        writer.WriteString("buildOperatingSystem", record.BuildOperatingSystem);
        writer.WriteString("dotnetSdkVersion", record.DotnetSdkVersion);
        writer.WriteString(
            "createdAtUtc",
            record.CreatedAtUtc.ToUniversalTime());
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] CanonicalizeRevocationPayload(
        SignerRevocationRecord record)
    {
        ReleaseTrustValidators.ValidateSignerRevocationPayload(record);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("schemaVersion", record.SchemaVersion);
        writer.WriteNumber("revision", record.Revision);
        writer.WriteString("authorityId", record.AuthorityId);
        writer.WriteString(
            "effectiveAtUtc",
            record.EffectiveAtUtc.ToUniversalTime());
        WriteSortedStrings(
            writer,
            "revokedPolicyIds",
            record.RevokedPolicyIds);
        WriteSortedStrings(
            writer,
            "revokedCertificateThumbprints",
            record.RevokedCertificateThumbprints.Select(value =>
                value.ToUpperInvariant()));
        writer.WriteString("reasonCode", record.ReasonCode);
        writer.WriteString(
            "algorithm",
            JsonNamingPolicy.CamelCase.ConvertName(record.Algorithm.ToString()));
        writer.WriteString(
            "authorityCertificateBase64",
            record.AuthorityCertificateBase64);
        writer.WriteString(
            "signedAtUtc",
            record.SignedAtUtc.ToUniversalTime());
        writer.WriteEndObject();
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] Canonicalize(SignerRevocationRecord record)
    {
        ReleaseTrustValidators.ValidateSignerRevocationRecord(record);
        return CanonicalizeRevocationPayload(record);
    }

    public static string Sha256(ProductionSignerPolicy policy) =>
        Hash(Canonicalize(policy));

    public static string Sha256(
        AuthenticatedProductionSignerPolicy envelope) =>
        Hash(CanonicalizePolicyEnvelopePayload(envelope));

    public static string Sha256(ReleasePromotionRecord record) =>
        Hash(Canonicalize(record));

    public static string Sha256(ReleaseProvenanceRecord record) =>
        Hash(Canonicalize(record));

    public static string Sha256(SignerRevocationRecord record) =>
        Hash(Canonicalize(record));

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteSortedStrings(
        Utf8JsonWriter writer,
        string propertyName,
        IEnumerable<string> values,
        IComparer<string>? comparer = null)
    {
        writer.WritePropertyName(propertyName);
        writer.WriteStartArray();
        foreach (var value in values.OrderBy(
            item => item,
            comparer ?? StringComparer.Ordinal))
        {
            writer.WriteStringValue(value);
        }
        writer.WriteEndArray();
    }
}
