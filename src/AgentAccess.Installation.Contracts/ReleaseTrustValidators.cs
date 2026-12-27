using System.Text.RegularExpressions;

namespace AgentAccess.Installation.Contracts;

public static partial class ReleaseTrustValidators
{
    public static void ValidateProductionSignerPolicy(ProductionSignerPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!string.Equals(policy.SchemaVersion, AgentAccessReleaseTrustVersion.Schema, StringComparison.Ordinal)
            || !InstallationValidators.IsIdentifier(policy.PolicyId)
            || policy.Generation < 1
            || string.IsNullOrWhiteSpace(policy.PublisherSubject)
            || policy.PublisherSubject.Length > 512
            || policy.PublisherSubject.Any(char.IsControl)
            || !IsBoundedUnique(policy.AllowedCertificateThumbprints, AgentAccessReleaseTrustVersion.MaximumCertificateIdentities, IsThumbprint)
            || !IsBoundedUnique(policy.RequiredEnhancedKeyUsageOids, 16, IsOid)
            || !IsBoundedUnique(policy.AllowedPublicKeyAlgorithms, 8, InstallationValidators.IsIdentifier)
            || !IsBoundedUnique(policy.AllowedDigestAlgorithms, 8, InstallationValidators.IsIdentifier)
            || policy.MinimumRsaKeySizeBits is < AgentAccessReleaseTrustVersion.MinimumRsaKeySizeBits
                or > AgentAccessReleaseTrustVersion.MaximumRsaKeySizeBits
            || policy.PreviousPolicyIds is null
            || policy.PreviousPolicyIds.Count > AgentAccessReleaseTrustVersion.MaximumPolicyGenerations
            || policy.PreviousPolicyIds.Distinct(StringComparer.Ordinal).Count() != policy.PreviousPolicyIds.Count
            || policy.PreviousPolicyIds.Any(value =>
                !InstallationValidators.IsIdentifier(value)
                || string.Equals(value, policy.PolicyId, StringComparison.Ordinal))
            || !InstallationValidators.IsVersion(policy.MinimumProductVersion)
            || policy.RetiresAtUtc is not null
                && policy.RetiresAtUtc <= policy.EffectiveAtUtc)
        {
            throw Failure("RELEASE_SIGNER_POLICY_INVALID");
        }

        ValidateTimestampPolicy(policy.Timestamp, production: true);
        ValidateRevocationPolicy(policy.Revocation, production: true);
        if (!policy.RequiredEnhancedKeyUsageOids.Contains(
                "1.3.6.1.5.5.7.3.3",
                StringComparer.Ordinal)
            || !policy.AllowedPublicKeyAlgorithms.Contains(
                "rsa",
                StringComparer.OrdinalIgnoreCase)
            || !policy.AllowedDigestAlgorithms.Contains(
                "sha256",
                StringComparer.OrdinalIgnoreCase))
        {
            throw Failure("RELEASE_SIGNER_POLICY_INVALID");
        }
    }

    public static void ValidateReleasePolicyAuthority(
        ReleasePolicyAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        if (!string.Equals(
                authority.SchemaVersion,
                AgentAccessReleaseTrustVersion.Schema,
                StringComparison.Ordinal)
            || !InstallationValidators.IsIdentifier(authority.AuthorityId)
            || string.IsNullOrWhiteSpace(authority.AuthoritySubject)
            || authority.AuthoritySubject.Length > 512
            || authority.AuthoritySubject.Any(char.IsControl)
            || !IsBoundedUnique(
                authority.AllowedCertificateThumbprints,
                AgentAccessReleaseTrustVersion.MaximumCertificateIdentities,
                IsThumbprint)
            || !IsBoundedUnique(
                authority.AllowedSignatureAlgorithms,
                8,
                InstallationValidators.IsIdentifier)
            || !authority.AllowedSignatureAlgorithms.Contains(
                "rsa-sha256",
                StringComparer.OrdinalIgnoreCase)
            || authority.MinimumRsaKeySizeBits is < AgentAccessReleaseTrustVersion.MinimumRsaKeySizeBits
                or > AgentAccessReleaseTrustVersion.MaximumRsaKeySizeBits
            || authority.MinimumPolicyGeneration < 1
            || authority.MinimumRevocationRevision < 0)
        {
            throw Failure("RELEASE_POLICY_AUTHORITY_INVALID");
        }
    }

    public static void ValidateAuthenticatedProductionSignerPolicy(
        AuthenticatedProductionSignerPolicy envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ValidateProductionSignerPolicy(envelope.Policy);
        if (!string.Equals(
                envelope.SchemaVersion,
                AgentAccessReleaseTrustVersion.Schema,
                StringComparison.Ordinal)
            || !InstallationValidators.IsIdentifier(envelope.AuthorityId)
            || !Enum.IsDefined(envelope.Algorithm)
            || !TryDecodeBounded(
                envelope.AuthorityCertificateBase64,
                AgentAccessReleaseTrustVersion.MaximumEncodedCertificateBytes)
            || !TryDecodeBounded(
                envelope.SignatureBase64,
                AgentAccessReleaseTrustVersion.MaximumSignatureBytes))
        {
            throw Failure("RELEASE_SIGNER_POLICY_ENVELOPE_INVALID");
        }
    }

    public static void ValidateTimestampPolicy(
        TimestampPolicy policy,
        bool production)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.AllowedAuthoritySubjects is null
            || policy.AllowedAuthorityThumbprints is null
            || policy.MaximumFutureSkewSeconds is < 0 or > 600
            || policy.MaximumAgeDays is < 1 or > 3650
            || policy.AllowedAuthoritySubjects.Count is < 1
                or > AgentAccessReleaseTrustVersion.MaximumCertificateIdentities
            || policy.AllowedAuthoritySubjects.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != policy.AllowedAuthoritySubjects.Count
            || policy.AllowedAuthoritySubjects.Any(value =>
                string.IsNullOrWhiteSpace(value)
                || value.Length > 512
                || value.Any(char.IsControl))
            || !IsBoundedUnique(
                policy.AllowedAuthorityThumbprints,
                AgentAccessReleaseTrustVersion.MaximumCertificateIdentities,
                IsThumbprint)
            || production && !policy.Required)
        {
            throw Failure("RELEASE_TIMESTAMP_POLICY_INVALID");
        }
    }

    public static void ValidateRevocationPolicy(
        RevocationPolicy policy,
        bool production)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.TimeoutSeconds is < 1 or > 120
            || policy.MaximumCacheAgeHours is < 0 or > 168
            || !Enum.IsDefined(policy.NetworkFailureBehavior)
            || production && (!policy.Required
                || policy.AllowFreshCachedResult
                || policy.MaximumCacheAgeHours != 0
                || policy.NetworkFailureBehavior
                    != RevocationNetworkFailureBehavior.FailClosed))
        {
            throw Failure("RELEASE_REVOCATION_POLICY_INVALID");
        }
    }

    public static void ValidateSignerRevocationPayload(
        SignerRevocationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var identities = checked(
            (record.RevokedPolicyIds?.Count ?? 0)
            + (record.RevokedCertificateThumbprints?.Count ?? 0));
        if (!string.Equals(record.SchemaVersion, AgentAccessReleaseTrustVersion.Schema, StringComparison.Ordinal)
            || record.Revision < 1
            || !InstallationValidators.IsIdentifier(record.AuthorityId)
            || record.RevokedPolicyIds is null
            || record.RevokedCertificateThumbprints is null
            || identities is < 1 or > 64
            || record.RevokedPolicyIds.Count > 32
            || record.RevokedPolicyIds.Distinct(StringComparer.Ordinal).Count()
                != record.RevokedPolicyIds.Count
            || record.RevokedPolicyIds.Any(value => !InstallationValidators.IsIdentifier(value))
            || record.RevokedCertificateThumbprints.Count > 32
            || record.RevokedCertificateThumbprints.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != record.RevokedCertificateThumbprints.Count
            || record.RevokedCertificateThumbprints.Any(value => !IsThumbprint(value))
            || !IsReasonCode(record.ReasonCode)
            || !Enum.IsDefined(record.Algorithm)
            || !TryDecodeBounded(
                record.AuthorityCertificateBase64,
                AgentAccessReleaseTrustVersion.MaximumEncodedCertificateBytes)
            || record.SignedAtUtc < record.EffectiveAtUtc - TimeSpan.FromDays(1)
            || record.SignedAtUtc > record.EffectiveAtUtc + TimeSpan.FromDays(1))
        {
            throw Failure("RELEASE_SIGNER_REVOCATION_INVALID");
        }
    }

    public static void ValidateReleaseTrustState(ReleaseTrustState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!string.Equals(
                state.SchemaVersion,
                AgentAccessReleaseTrustVersion.Schema,
                StringComparison.Ordinal)
            || !InstallationValidators.IsIdentifier(state.ActivePolicyId)
            || state.ActivePolicyGeneration < 1
            || state.AcceptedPolicyIds is null
            || state.AcceptedPolicyIds.Count is < 1
                or > AgentAccessReleaseTrustVersion.MaximumPolicyGenerations
            || state.AcceptedPolicyIds.Distinct(StringComparer.Ordinal).Count()
                != state.AcceptedPolicyIds.Count
            || state.AcceptedPolicyIds.Any(value =>
                !InstallationValidators.IsIdentifier(value))
            || !state.AcceptedPolicyIds.Contains(
                state.ActivePolicyId,
                StringComparer.Ordinal)
            || state.HighestRevocationRevision < 0)
        {
            throw Failure("RELEASE_TRUST_STATE_INVALID");
        }
    }

    public static void ValidateSignerRevocationRecord(
        SignerRevocationRecord record)
    {
        ValidateSignerRevocationPayload(record);
        if (!TryDecodeBounded(
                record.SignatureBase64,
                AgentAccessReleaseTrustVersion.MaximumSignatureBytes))
        {
            throw Failure("RELEASE_SIGNER_REVOCATION_INVALID");
        }
    }

    public static void ValidatePromotionRecord(ReleasePromotionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!string.Equals(record.SchemaVersion, AgentAccessReleaseTrustVersion.Schema, StringComparison.Ordinal)
            || !Enum.IsDefined(record.State)
            || !IsCommitSha(record.SourceCommitSha)
            || record.BranchAheadCount < 0
            || record.BranchBehindCount < 0
            || !InstallationValidators.IsVersion(record.ProductVersion)
            || !Enum.IsDefined(record.Architecture)
            || !InstallationValidators.IsIdentifier(record.PackageId)
            || !InstallationValidators.IsSha256(record.ArchiveSha256)
            || !InstallationValidators.IsSha256(record.ManifestSha256)
            || !InstallationValidators.IsSha256(record.SbomSha256)
            || !InstallationValidators.IsSha256(record.ProvenanceSha256)
            || !Enum.IsDefined(record.SignerProfile)
            || !InstallationValidators.IsIdentifier(record.SignerPolicyId)
            || !IsThumbprint(record.SignerCertificateThumbprint)
            || record.TimestampSignerCertificateThumbprint is not null
                && !IsThumbprint(record.TimestampSignerCertificateThumbprint)
            || record.CompatibilityVersion < 1
            || record.StateMigrationVersion < 1
            || !InstallationValidators.IsVersion(record.MinimumRollbackVersion)
            || record.Checks is null
            || record.Checks.Count is < 1 or > AgentAccessReleaseTrustVersion.MaximumChecks
            || record.Checks.Any(value =>
                value is null
                || !InstallationValidators.IsIdentifier(value.Name)
                || value.EvidenceSha256 is not null
                    && !InstallationValidators.IsSha256(value.EvidenceSha256))
            || record.Checks.Select(value => value.Name).Distinct(StringComparer.Ordinal).Count()
                != record.Checks.Count
            || record.KnownLimitations is null
            || record.KnownLimitations.Count > AgentAccessReleaseTrustVersion.MaximumLimitations
            || record.KnownLimitations.Any(value =>
                string.IsNullOrWhiteSpace(value)
                || value.Length > 512
                || value.Any(char.IsControl))
            || record.OwnerApprovalReference is not null
                && (record.OwnerApprovalReference.Length is < 1 or > 256
                    || record.OwnerApprovalReference.Any(char.IsControl)))
        {
            throw Failure("RELEASE_PROMOTION_INVALID");
        }

        if (!record.SourceTreeClean)
        {
            throw Failure("RELEASE_PROMOTION_SOURCE_DIRTY");
        }
        if (record.BranchAheadCount != 0 || record.BranchBehindCount != 0)
        {
            throw Failure("RELEASE_PROMOTION_SOURCE_DIVERGENT");
        }

        if (RequiresTimestamp(record.State)
            && (record.TimestampUtc is null
                || record.TimestampSignerCertificateThumbprint is null))
        {
            throw Failure("RELEASE_PROMOTION_TIMESTAMP_IDENTITY_REQUIRED");
        }
        if ((record.TimestampUtc is null)
            != (record.TimestampSignerCertificateThumbprint is null))
        {
            throw Failure("RELEASE_PROMOTION_TIMESTAMP_IDENTITY_INVALID");
        }
        if (RequiresProductionTrust(record.State)
            && record.SignerProfile != SigningProfile.Production)
        {
            throw Failure("RELEASE_PROMOTION_PRODUCTION_TRUST_REQUIRED");
        }
        if (record.State == ReleasePromotionState.DevelopmentSigned
            && record.SignerProfile != SigningProfile.Development)
        {
            throw Failure("RELEASE_PROMOTION_DEVELOPMENT_PROFILE_REQUIRED");
        }
        if (RequiresPassingChecks(record.State)
            && record.Checks.Any(value => !value.Passed))
        {
            throw Failure("RELEASE_PROMOTION_CHECK_FAILED");
        }
        if (RequiresOwnerApproval(record.State)
            && string.IsNullOrWhiteSpace(record.OwnerApprovalReference))
        {
            throw Failure("RELEASE_PROMOTION_APPROVAL_REQUIRED");
        }
    }

    public static void ValidateProvenanceRecord(
        ReleaseProvenanceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!string.Equals(
                record.SchemaVersion,
                AgentAccessReleaseTrustVersion.Schema,
                StringComparison.Ordinal)
            || !InstallationValidators.IsIdentifier(record.BuilderId)
            || !IsCommitSha(record.SourceCommitSha)
            || record.BranchAheadCount < 0
            || record.BranchBehindCount < 0
            || !InstallationValidators.IsVersion(record.ProductVersion)
            || !Enum.IsDefined(record.Architecture)
            || !InstallationValidators.IsIdentifier(record.PackageId)
            || !InstallationValidators.IsSha256(record.ManifestSha256)
            || !InstallationValidators.IsSha256(record.SbomSha256)
            || !Enum.IsDefined(record.SignerProfile)
            || !InstallationValidators.IsIdentifier(record.SignerPolicyId)
            || !IsThumbprint(record.SignerCertificateThumbprint)
            || record.TimestampSignerCertificateThumbprint is not null
                && !IsThumbprint(record.TimestampSignerCertificateThumbprint)
            || (record.TimestampUtc is null)
                != (record.TimestampSignerCertificateThumbprint is null)
            || record.SignerProfile == SigningProfile.Production
                && record.TimestampUtc is null
            || record.CompatibilityVersion < 1
            || record.StateMigrationVersion < 1
            || !InstallationValidators.IsVersion(record.MinimumRollbackVersion)
            || !InstallationValidators.IsIdentifier(record.BuildOperatingSystem)
            || !InstallationValidators.IsVersion(record.DotnetSdkVersion))
        {
            throw Failure("RELEASE_PROVENANCE_INVALID");
        }
        if (!record.SourceTreeClean)
        {
            throw Failure("RELEASE_PROVENANCE_SOURCE_DIRTY");
        }
        if (record.BranchAheadCount != 0 || record.BranchBehindCount != 0)
        {
            throw Failure("RELEASE_PROVENANCE_SOURCE_DIVERGENT");
        }
    }

    public static bool IsCommitSha(string? value) =>
        value is { Length: 40 } && value.All(char.IsAsciiHexDigit);

    public static bool RequiresTimestamp(ReleasePromotionState state) =>
        state is ReleasePromotionState.ProductionSigned
            or ReleasePromotionState.Verified
            or ReleasePromotionState.Approved
            or ReleasePromotionState.Published;

    public static bool RequiresPassingChecks(ReleasePromotionState state) =>
        state is ReleasePromotionState.Verified
            or ReleasePromotionState.Approved
            or ReleasePromotionState.Published;

    public static bool RequiresProductionTrust(ReleasePromotionState state) =>
        state is ReleasePromotionState.ProductionSigned
            or ReleasePromotionState.Verified
            or ReleasePromotionState.Approved
            or ReleasePromotionState.Published;

    public static bool RequiresOwnerApproval(ReleasePromotionState state) =>
        state is ReleasePromotionState.Approved
            or ReleasePromotionState.Published
            or ReleasePromotionState.Revoked;

    private static bool IsBoundedUnique(
        IReadOnlyList<string>? values,
        int maximum,
        Func<string, bool> validator) =>
        values is not null
        && values.Count is >= 1
        && values.Count <= maximum
        && values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == values.Count
        && values.All(validator);

    private static bool IsThumbprint(string value) =>
        value is { Length: >= 40 and <= 128 }
        && value.All(char.IsAsciiHexDigit);

    private static bool IsOid(string value) =>
        value is { Length: >= 3 and <= 128 }
        && OidPattern().IsMatch(value);

    private static bool IsReasonCode(string value) =>
        value is { Length: >= 1 and <= 96 }
        && value.All(character =>
            char.IsAsciiLetterUpper(character)
            || char.IsAsciiDigit(character)
            || character == '_');

    private static bool TryDecodeBounded(string value, int maximumBytes)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > checked(maximumBytes * 2))
        {
            return false;
        }
        try
        {
            var bytes = Convert.FromBase64String(value);
            return bytes.Length is > 0 && bytes.Length <= maximumBytes;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static InstallationContractException Failure(string code) =>
        new(code, "The release trust document violates its bounded contract.");

    [GeneratedRegex("^[0-9]+(?:\\.[0-9]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex OidPattern();
}
