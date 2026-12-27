using System.Text.Json.Serialization;

namespace AgentAccess.Installation.Contracts;

public static class AgentAccessReleaseTrustVersion
{
    public const string Schema = "1.0";
    public const int MaximumPolicyGenerations = 8;
    public const int MaximumCertificateIdentities = 16;
    public const int MaximumChecks = 256;
    public const int MaximumLimitations = 64;
    public const int MaximumEncodedCertificateBytes = 64 * 1024;
    public const int MaximumSignatureBytes = 16 * 1024;
    public const int MinimumRsaKeySizeBits = 2048;
    public const int MaximumRsaKeySizeBits = 16384;
}

public enum RevocationNetworkFailureBehavior
{
    FailClosed,
    AllowFreshCachedDevelopmentOnly
}

public enum ReleasePromotionState
{
    Built,
    DevelopmentSigned,
    ProductionSigned,
    Verified,
    Approved,
    Published,
    Revoked
}

public sealed record TimestampPolicy(
    [property: JsonRequired] bool Required,
    [property: JsonRequired] IReadOnlyList<string> AllowedAuthoritySubjects,
    [property: JsonRequired] IReadOnlyList<string> AllowedAuthorityThumbprints,
    [property: JsonRequired] int MaximumFutureSkewSeconds,
    [property: JsonRequired] int MaximumAgeDays);

public sealed record RevocationPolicy(
    [property: JsonRequired] bool Required,
    [property: JsonRequired] int TimeoutSeconds,
    [property: JsonRequired] bool AllowFreshCachedResult,
    [property: JsonRequired] int MaximumCacheAgeHours,
    [property: JsonRequired] RevocationNetworkFailureBehavior NetworkFailureBehavior);

public sealed record ProductionSignerPolicy(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string PolicyId,
    [property: JsonRequired] int Generation,
    [property: JsonRequired] string PublisherSubject,
    [property: JsonRequired] IReadOnlyList<string> AllowedCertificateThumbprints,
    [property: JsonRequired] IReadOnlyList<string> RequiredEnhancedKeyUsageOids,
    [property: JsonRequired] IReadOnlyList<string> AllowedPublicKeyAlgorithms,
    [property: JsonRequired] IReadOnlyList<string> AllowedDigestAlgorithms,
    [property: JsonRequired] int MinimumRsaKeySizeBits,
    [property: JsonRequired] TimestampPolicy Timestamp,
    [property: JsonRequired] RevocationPolicy Revocation,
    [property: JsonRequired] DateTimeOffset EffectiveAtUtc,
    DateTimeOffset? RetiresAtUtc,
    [property: JsonRequired] IReadOnlyList<string> PreviousPolicyIds,
    [property: JsonRequired] string MinimumProductVersion);

public sealed record ReleasePolicyAuthority(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string AuthorityId,
    [property: JsonRequired] string AuthoritySubject,
    [property: JsonRequired] IReadOnlyList<string> AllowedCertificateThumbprints,
    [property: JsonRequired] IReadOnlyList<string> AllowedSignatureAlgorithms,
    [property: JsonRequired] int MinimumRsaKeySizeBits,
    [property: JsonRequired] int MinimumPolicyGeneration,
    [property: JsonRequired] long MinimumRevocationRevision);

public sealed record AuthenticatedProductionSignerPolicy(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string AuthorityId,
    [property: JsonRequired] ProductionSignerPolicy Policy,
    [property: JsonRequired] ManifestSignatureAlgorithm Algorithm,
    [property: JsonRequired] string AuthorityCertificateBase64,
    [property: JsonRequired] string SignatureBase64,
    [property: JsonRequired] DateTimeOffset SignedAtUtc);

public sealed record SignerRevocationRecord(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] long Revision,
    [property: JsonRequired] string AuthorityId,
    [property: JsonRequired] DateTimeOffset EffectiveAtUtc,
    [property: JsonRequired] IReadOnlyList<string> RevokedPolicyIds,
    [property: JsonRequired] IReadOnlyList<string> RevokedCertificateThumbprints,
    [property: JsonRequired] string ReasonCode,
    [property: JsonRequired] ManifestSignatureAlgorithm Algorithm,
    [property: JsonRequired] string AuthorityCertificateBase64,
    [property: JsonRequired] string SignatureBase64,
    [property: JsonRequired] DateTimeOffset SignedAtUtc);

public sealed record ReleaseTrustState(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string ActivePolicyId,
    [property: JsonRequired] int ActivePolicyGeneration,
    [property: JsonRequired] IReadOnlyList<string> AcceptedPolicyIds,
    [property: JsonRequired] long HighestRevocationRevision,
    [property: JsonRequired] DateTimeOffset UpdatedAtUtc);

public sealed record ReleasePromotionCheck(
    [property: JsonRequired] string Name,
    [property: JsonRequired] bool Passed,
    string? EvidenceSha256 = null);

public sealed record ReleaseProvenanceRecord(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string BuilderId,
    [property: JsonRequired] string SourceCommitSha,
    [property: JsonRequired] bool SourceTreeClean,
    [property: JsonRequired] int BranchAheadCount,
    [property: JsonRequired] int BranchBehindCount,
    [property: JsonRequired] string ProductVersion,
    [property: JsonRequired] PackageArchitecture Architecture,
    [property: JsonRequired] string PackageId,
    [property: JsonRequired] string ManifestSha256,
    [property: JsonRequired] string SbomSha256,
    [property: JsonRequired] SigningProfile SignerProfile,
    [property: JsonRequired] string SignerPolicyId,
    [property: JsonRequired] string SignerCertificateThumbprint,
    string? TimestampSignerCertificateThumbprint,
    DateTimeOffset? TimestampUtc,
    [property: JsonRequired] int CompatibilityVersion,
    [property: JsonRequired] int StateMigrationVersion,
    [property: JsonRequired] string MinimumRollbackVersion,
    [property: JsonRequired] string BuildOperatingSystem,
    [property: JsonRequired] string DotnetSdkVersion,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc);

public sealed record ReleasePromotionRecord(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] ReleasePromotionState State,
    [property: JsonRequired] string SourceCommitSha,
    [property: JsonRequired] bool SourceTreeClean,
    [property: JsonRequired] int BranchAheadCount,
    [property: JsonRequired] int BranchBehindCount,
    [property: JsonRequired] string ProductVersion,
    [property: JsonRequired] PackageArchitecture Architecture,
    [property: JsonRequired] string PackageId,
    [property: JsonRequired] string ArchiveSha256,
    [property: JsonRequired] string ManifestSha256,
    [property: JsonRequired] string SbomSha256,
    [property: JsonRequired] string ProvenanceSha256,
    [property: JsonRequired] SigningProfile SignerProfile,
    [property: JsonRequired] string SignerPolicyId,
    [property: JsonRequired] string SignerCertificateThumbprint,
    string? TimestampSignerCertificateThumbprint,
    DateTimeOffset? TimestampUtc,
    [property: JsonRequired] int CompatibilityVersion,
    [property: JsonRequired] int StateMigrationVersion,
    [property: JsonRequired] string MinimumRollbackVersion,
    [property: JsonRequired] IReadOnlyList<ReleasePromotionCheck> Checks,
    [property: JsonRequired] IReadOnlyList<string> KnownLimitations,
    string? OwnerApprovalReference,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc);

public sealed record ReleasePromotionEvidence(
    string SourceCommitSha,
    bool SourceTreeClean,
    int BranchAheadCount,
    int BranchBehindCount,
    string ProductVersion,
    PackageArchitecture Architecture,
    string PackageId,
    string ArchiveSha256,
    string ManifestSha256,
    string SbomSha256,
    string ProvenanceSha256,
    SigningProfile SignerProfile,
    string SignerPolicyId,
    string SignerCertificateThumbprint,
    string? TimestampSignerCertificateThumbprint,
    DateTimeOffset? TimestampUtc,
    int CompatibilityVersion,
    int StateMigrationVersion,
    string MinimumRollbackVersion,
    ReleaseTrustDecision? ProductionTrustDecision);

public sealed record ReleaseTrustDecision(
    [property: JsonRequired] bool Trusted,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string PolicyId,
    string? SignerThumbprint = null,
    DateTimeOffset? TrustedSigningTimeUtc = null,
    long? RevocationRevision = null);
