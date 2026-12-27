using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public static class ReleasePromotionEvaluator
{
    public static IReadOnlyList<string> RequiredVerifiedChecks { get; } =
    [
        "packageVerification",
        "publicContract",
        "releaseBuild",
        "releaseTrust",
        "sourceEvidence"
    ];

    public static ReleaseTrustDecision Evaluate(
        ReleasePromotionRecord record,
        ReleasePromotionEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(evidence);
        ReleaseTrustValidators.ValidatePromotionRecord(record);

        if (!evidence.SourceTreeClean)
        {
            throw Failure("RELEASE_PROMOTION_SOURCE_DIRTY");
        }
        if (evidence.BranchAheadCount != 0 || evidence.BranchBehindCount != 0)
        {
            throw Failure("RELEASE_PROMOTION_SOURCE_DIVERGENT");
        }
        if (!Same(record.SourceCommitSha, evidence.SourceCommitSha))
        {
            throw Failure("RELEASE_PROMOTION_MIXED_SOURCE");
        }
        if (!string.Equals(
                record.ProductVersion,
                evidence.ProductVersion,
                StringComparison.Ordinal)
            || record.Architecture != evidence.Architecture
            || !string.Equals(
                record.PackageId,
                evidence.PackageId,
                StringComparison.Ordinal)
            || record.CompatibilityVersion != evidence.CompatibilityVersion
            || record.StateMigrationVersion != evidence.StateMigrationVersion
            || !string.Equals(
                record.MinimumRollbackVersion,
                evidence.MinimumRollbackVersion,
                StringComparison.Ordinal))
        {
            throw Failure("RELEASE_PROMOTION_PACKAGE_IDENTITY_MISMATCH");
        }
        if (!Same(record.ArchiveSha256, evidence.ArchiveSha256)
            || !Same(record.ManifestSha256, evidence.ManifestSha256)
            || !Same(record.SbomSha256, evidence.SbomSha256)
            || !Same(record.ProvenanceSha256, evidence.ProvenanceSha256))
        {
            throw Failure("RELEASE_PROMOTION_PACKAGE_CHANGED");
        }
        if (ReleaseTrustValidators.RequiresProductionTrust(record.State)
            && evidence.SignerProfile != SigningProfile.Production)
        {
            throw Failure(
                "RELEASE_PROMOTION_DEVELOPMENT_TRUST_REJECTED");
        }
        if (record.SignerProfile != evidence.SignerProfile
            || !string.Equals(
                record.SignerPolicyId,
                evidence.SignerPolicyId,
                StringComparison.Ordinal)
            || !Same(
                record.SignerCertificateThumbprint,
                evidence.SignerCertificateThumbprint))
        {
            throw Failure("RELEASE_PROMOTION_MIXED_SIGNER");
        }
        if (!SameNullable(
                record.TimestampSignerCertificateThumbprint,
                evidence.TimestampSignerCertificateThumbprint)
            || record.TimestampUtc?.ToUniversalTime()
                != evidence.TimestampUtc?.ToUniversalTime())
        {
            throw Failure("RELEASE_PROMOTION_TIMESTAMP_MISMATCH");
        }

        if (ReleaseTrustValidators.RequiresPassingChecks(record.State))
        {
            var names = record.Checks
                .Where(check => check.Passed)
                .Select(check => check.Name)
                .ToHashSet(StringComparer.Ordinal);
            if (RequiredVerifiedChecks.Any(name => !names.Contains(name)))
            {
                throw Failure("RELEASE_PROMOTION_REQUIRED_CHECK_MISSING");
            }
        }

        if (ReleaseTrustValidators.RequiresProductionTrust(record.State))
        {
            var trust = evidence.ProductionTrustDecision;
            if (trust is null || !trust.Trusted)
            {
                throw Failure(
                    trust?.Code
                        ?? "RELEASE_PROMOTION_PRODUCTION_TRUST_MISSING");
            }
            if (!string.Equals(
                    trust.PolicyId,
                    record.SignerPolicyId,
                    StringComparison.Ordinal)
                || !Same(
                    trust.SignerThumbprint,
                    record.SignerCertificateThumbprint)
                || trust.TrustedSigningTimeUtc?.ToUniversalTime()
                    != record.TimestampUtc?.ToUniversalTime())
            {
                throw Failure("RELEASE_PROMOTION_TRUST_DECISION_MISMATCH");
            }
            return trust;
        }

        if (evidence.SignerProfile == SigningProfile.Production
            && evidence.ProductionTrustDecision is not { Trusted: true })
        {
            throw Failure("RELEASE_PROMOTION_PRODUCTION_TRUST_MISSING");
        }

        return new ReleaseTrustDecision(
            true,
            "RELEASE_PROMOTION_DEVELOPMENT_ONLY",
            record.SignerPolicyId,
            record.SignerCertificateThumbprint,
            record.TimestampUtc);
    }

    private static bool Same(string? left, string? right) =>
        left is not null
        && right is not null
        && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool SameNullable(string? left, string? right) =>
        left is null && right is null || Same(left, right);

    private static InstallationContractException Failure(string code) =>
        new(code, "The release promotion evidence failed closed.");
}
