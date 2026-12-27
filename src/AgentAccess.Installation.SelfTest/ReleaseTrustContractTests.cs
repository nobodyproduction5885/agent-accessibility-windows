using System.Text;
using AgentAccess.Installation.Contracts;

internal static class ReleaseTrustContractTests
{
    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("release trust accepts production policy", ValidProductionPolicy),
            new("release trust requires production timestamp", ProductionTimestampRequired),
            new("release trust requires fail-closed revocation", ProductionRevocationFailClosed),
            new("release trust requires code-signing EKU", CodeSigningEkuRequired),
            new("release trust rejects duplicate certificate identity", DuplicateCertificateIdentity),
            new("release signer policy canonicalization is stable", PolicyCanonicalStable),
            new("release trust accepts signer revocation", ValidSignerRevocation),
            new("release trust rejects empty signer revocation", EmptySignerRevocation),
            new("release trust rejects malformed revocation signature", MalformedRevocationSignature),
            new("signer revocation payload excludes signature", RevocationPayloadExcludesSignature),
            new("release promotion accepts development candidate", DevelopmentPromotion),
            new("release promotion requires production timestamp", PromotionTimestampRequired),
            new("release promotion rejects dirty and divergent source", PromotionSourceStateRequired),
            new("release promotion rejects development trust as production", PromotionProductionTrustRequired),
            new("release promotion rejects failed verified check", VerifiedCheckFailure),
            new("release promotion requires owner approval", OwnerApprovalRequired),
            new("release promotion revoked state requires owner approval", RevokedApprovalRequired),
            new("release promotion accepts approved record", ApprovedPromotion),
            new("release promotion requirements are explicit", PromotionRequirementsExplicit),
            new("release promotion canonicalization is stable", PromotionCanonicalStable),
            new("release provenance is strict and canonical", ProvenanceStrictAndCanonical),
            new("signer revocation canonicalization is stable", RevocationCanonicalStable),
            new("release promotion rejects invalid source SHA", InvalidSourceSha),
            new("release trust JSON rejects unknown member", UnknownMember)
        ]);
    }

    private static Task ValidProductionPolicy()
    {
        ReleaseTrustValidators.ValidateProductionSignerPolicy(Policy());
        return Task.CompletedTask;
    }

    private static Task ProductionTimestampRequired()
    {
        TestAssert.Code(
            "RELEASE_TIMESTAMP_POLICY_INVALID",
            () => ReleaseTrustValidators.ValidateProductionSignerPolicy(
                Policy() with
                {
                    Timestamp = Policy().Timestamp with { Required = false }
                }));
        return Task.CompletedTask;
    }

    private static Task ProductionRevocationFailClosed()
    {
        foreach (var invalid in new[]
        {
            Policy().Revocation with
            {
                NetworkFailureBehavior =
                    RevocationNetworkFailureBehavior
                        .AllowFreshCachedDevelopmentOnly
            },
            Policy().Revocation with { AllowFreshCachedResult = true },
            Policy().Revocation with { MaximumCacheAgeHours = 1 }
        })
        {
            TestAssert.Code(
                "RELEASE_REVOCATION_POLICY_INVALID",
                () => ReleaseTrustValidators.ValidateProductionSignerPolicy(
                    Policy() with { Revocation = invalid }));
        }
        ReleaseTrustValidators.ValidateRevocationPolicy(
            Policy().Revocation with
            {
                AllowFreshCachedResult = true,
                MaximumCacheAgeHours = 24,
                NetworkFailureBehavior =
                    RevocationNetworkFailureBehavior
                        .AllowFreshCachedDevelopmentOnly
            },
            production: false);
        return Task.CompletedTask;
    }

    private static Task CodeSigningEkuRequired()
    {
        TestAssert.Code(
            "RELEASE_SIGNER_POLICY_INVALID",
            () => ReleaseTrustValidators.ValidateProductionSignerPolicy(
                Policy() with { RequiredEnhancedKeyUsageOids = ["1.2.3.4"] }));
        return Task.CompletedTask;
    }

    private static Task DuplicateCertificateIdentity()
    {
        var value = Thumbprint('A');
        TestAssert.Code(
            "RELEASE_SIGNER_POLICY_INVALID",
            () => ReleaseTrustValidators.ValidateProductionSignerPolicy(
                Policy() with { AllowedCertificateThumbprints = [value, value] }));
        return Task.CompletedTask;
    }

    private static Task PolicyCanonicalStable()
    {
        var policy = Policy() with
        {
            AllowedCertificateThumbprints = [Thumbprint('B'), Thumbprint('A')],
            RequiredEnhancedKeyUsageOids = ["1.3.6.1.5.5.7.3.3", "1.2.3.4"],
            PreviousPolicyIds = ["policy-b", "policy-a"]
        };
        var reordered = policy with
        {
            AllowedCertificateThumbprints = policy.AllowedCertificateThumbprints
                .Reverse().ToArray(),
            RequiredEnhancedKeyUsageOids = policy.RequiredEnhancedKeyUsageOids
                .Reverse().ToArray(),
            PreviousPolicyIds = policy.PreviousPolicyIds.Reverse().ToArray()
        };
        TestAssert.True(
            ReleaseTrustCanonicalizer.Canonicalize(policy).SequenceEqual(
                ReleaseTrustCanonicalizer.Canonicalize(reordered)));
        TestAssert.Equal(
            ReleaseTrustCanonicalizer.Sha256(policy),
            ReleaseTrustCanonicalizer.Sha256(reordered));
        return Task.CompletedTask;
    }

    private static Task ValidSignerRevocation()
    {
        ReleaseTrustValidators.ValidateSignerRevocationRecord(Revocation());
        return Task.CompletedTask;
    }

    private static Task EmptySignerRevocation()
    {
        TestAssert.Code(
            "RELEASE_SIGNER_REVOCATION_INVALID",
            () => ReleaseTrustValidators.ValidateSignerRevocationRecord(
                Revocation() with
                {
                    RevokedPolicyIds = [],
                    RevokedCertificateThumbprints = []
                }));
        return Task.CompletedTask;
    }

    private static Task MalformedRevocationSignature()
    {
        TestAssert.Code(
            "RELEASE_SIGNER_REVOCATION_INVALID",
            () => ReleaseTrustValidators.ValidateSignerRevocationRecord(
                Revocation() with { SignatureBase64 = "not-base64" }));
        return Task.CompletedTask;
    }

    private static Task RevocationPayloadExcludesSignature()
    {
        var first = Revocation();
        var second = first with
        {
            SignatureBase64 = Convert.ToBase64String([7, 8, 9])
        };
        TestAssert.True(
            ReleaseTrustCanonicalizer.CanonicalizeRevocationPayload(first)
                .SequenceEqual(
                    ReleaseTrustCanonicalizer.CanonicalizeRevocationPayload(second)));
        var changedPayload = first with { ReasonCode = "CERTIFICATE_RETIRED" };
        TestAssert.False(
            ReleaseTrustCanonicalizer.CanonicalizeRevocationPayload(first)
                .SequenceEqual(
                    ReleaseTrustCanonicalizer.CanonicalizeRevocationPayload(
                        changedPayload)));
        return Task.CompletedTask;
    }

    private static Task DevelopmentPromotion()
    {
        ReleaseTrustValidators.ValidatePromotionRecord(
            Promotion(ReleasePromotionState.DevelopmentSigned) with
            {
                TimestampUtc = null
            });
        return Task.CompletedTask;
    }

    private static Task PromotionTimestampRequired()
    {
        TestAssert.Code(
            "RELEASE_PROMOTION_TIMESTAMP_IDENTITY_REQUIRED",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.ProductionSigned) with
                {
                    TimestampUtc = null,
                    TimestampSignerCertificateThumbprint = null
                }));
        return Task.CompletedTask;
    }

    private static Task PromotionSourceStateRequired()
    {
        TestAssert.Code(
            "RELEASE_PROMOTION_SOURCE_DIRTY",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.DevelopmentSigned) with
                {
                    SourceTreeClean = false
                }));
        TestAssert.Code(
            "RELEASE_PROMOTION_SOURCE_DIVERGENT",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.DevelopmentSigned) with
                {
                    BranchBehindCount = 1
                }));
        return Task.CompletedTask;
    }

    private static Task PromotionProductionTrustRequired()
    {
        TestAssert.Code(
            "RELEASE_PROMOTION_PRODUCTION_TRUST_REQUIRED",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.ProductionSigned) with
                {
                    SignerProfile = SigningProfile.Development
                }));
        return Task.CompletedTask;
    }

    private static Task VerifiedCheckFailure()
    {
        TestAssert.Code(
            "RELEASE_PROMOTION_CHECK_FAILED",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.Verified) with
                {
                    Checks = [new ReleasePromotionCheck("build", false)]
                }));
        return Task.CompletedTask;
    }

    private static Task OwnerApprovalRequired()
    {
        TestAssert.Code(
            "RELEASE_PROMOTION_APPROVAL_REQUIRED",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.Approved) with
                {
                    OwnerApprovalReference = null
                }));
        return Task.CompletedTask;
    }

    private static Task RevokedApprovalRequired()
    {
        TestAssert.Code(
            "RELEASE_PROMOTION_APPROVAL_REQUIRED",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.Revoked) with
                {
                    TimestampUtc = null,
                    OwnerApprovalReference = null
                }));
        return Task.CompletedTask;
    }

    private static Task ApprovedPromotion()
    {
        ReleaseTrustValidators.ValidatePromotionRecord(
            Promotion(ReleasePromotionState.Approved));
        return Task.CompletedTask;
    }

    private static Task PromotionRequirementsExplicit()
    {
        TestAssert.False(ReleaseTrustValidators.RequiresTimestamp(
            ReleasePromotionState.DevelopmentSigned));
        TestAssert.True(ReleaseTrustValidators.RequiresTimestamp(
            ReleasePromotionState.ProductionSigned));
        TestAssert.True(ReleaseTrustValidators.RequiresPassingChecks(
            ReleasePromotionState.Verified));
        TestAssert.False(ReleaseTrustValidators.RequiresPassingChecks(
            ReleasePromotionState.Revoked));
        TestAssert.True(ReleaseTrustValidators.RequiresOwnerApproval(
            ReleasePromotionState.Revoked));
        return Task.CompletedTask;
    }

    private static Task PromotionCanonicalStable()
    {
        var record = Promotion(ReleasePromotionState.Verified) with
        {
            Checks =
            [
                new ReleasePromotionCheck("package", true, Sha('D')),
                new ReleasePromotionCheck("build", true, Sha('C'))
            ],
            KnownLimitations = ["second-user-not-run", "arm64-not-supported"]
        };
        var first = ReleaseTrustCanonicalizer.Canonicalize(record);
        var reordered = record with
        {
            Checks = record.Checks.Reverse().ToArray(),
            KnownLimitations = record.KnownLimitations.Reverse().ToArray()
        };
        var second = ReleaseTrustCanonicalizer.Canonicalize(reordered);
        TestAssert.True(first.SequenceEqual(second));
        TestAssert.Equal(
            ReleaseTrustCanonicalizer.Sha256(record),
            ReleaseTrustCanonicalizer.Sha256(reordered));
        return Task.CompletedTask;
    }

    private static Task RevocationCanonicalStable()
    {
        var record = Revocation() with
        {
            RevokedPolicyIds = ["policy-b", "policy-a"],
            RevokedCertificateThumbprints = [Thumbprint('B'), Thumbprint('A')]
        };
        var reordered = record with
        {
            RevokedPolicyIds = record.RevokedPolicyIds.Reverse().ToArray(),
            RevokedCertificateThumbprints = record
                .RevokedCertificateThumbprints.Reverse().ToArray()
        };
        TestAssert.True(
            ReleaseTrustCanonicalizer.Canonicalize(record).SequenceEqual(
                ReleaseTrustCanonicalizer.Canonicalize(reordered)));
        return Task.CompletedTask;
    }

    private static Task ProvenanceStrictAndCanonical()
    {
        var provenance = new ReleaseProvenanceRecord(
            AgentAccessReleaseTrustVersion.Schema,
            "agentaccess-private-bundle-builder-v1",
            new string('a', 40),
            true,
            0,
            0,
            "0.7.0-dev",
            PackageArchitecture.X64,
            "agentaccess-0.7.0-dev-x64",
            Sha('b'),
            Sha('c'),
            SigningProfile.Development,
            "agentaccess-development-1",
            Thumbprint('a'),
            null,
            null,
            1,
            1,
            "0.6.0-dev.12",
            "windows",
            "10.0.303",
            DateTimeOffset.Parse("2026-08-27T00:00:00Z"));
        ReleaseTrustValidators.ValidateProvenanceRecord(provenance);
        TestAssert.Equal(
            ReleaseTrustCanonicalizer.Sha256(provenance),
            ReleaseTrustCanonicalizer.Sha256(provenance with
            {
                SourceCommitSha = provenance.SourceCommitSha.ToUpperInvariant(),
                SignerCertificateThumbprint = provenance
                    .SignerCertificateThumbprint.ToLowerInvariant()
            }));
        TestAssert.Code(
            "RELEASE_PROVENANCE_SOURCE_DIRTY",
            () => ReleaseTrustValidators.ValidateProvenanceRecord(
                provenance with { SourceTreeClean = false }));
        return Task.CompletedTask;
    }

    private static Task InvalidSourceSha()
    {
        TestAssert.Code(
            "RELEASE_PROMOTION_INVALID",
            () => ReleaseTrustValidators.ValidatePromotionRecord(
                Promotion(ReleasePromotionState.Verified) with
                {
                    SourceCommitSha = "short"
                }));
        return Task.CompletedTask;
    }

    private static Task UnknownMember()
    {
        const string json =
            "{\"schemaVersion\":\"1.0\",\"state\":\"built\",\"unexpected\":true}";
        TestAssert.Code(
            "INSTALLATION_JSON_INVALID",
            () => InstallationJson.Deserialize<ReleasePromotionRecord>(
                Encoding.UTF8.GetBytes(json)));
        return Task.CompletedTask;
    }

    private static ProductionSignerPolicy Policy() =>
        new(
            AgentAccessReleaseTrustVersion.Schema,
            "agentaccess-production-1",
            1,
            "CN=AgentAccess Production",
            [Thumbprint('A')],
            ["1.3.6.1.5.5.7.3.3"],
            ["rsa"],
            ["sha256"],
            2048,
            new TimestampPolicy(
                true,
                ["CN=AgentAccess Test TSA"],
                [Thumbprint('B')],
                300,
                3650),
            new RevocationPolicy(
                true,
                15,
                false,
                0,
                RevocationNetworkFailureBehavior.FailClosed),
            DateTimeOffset.Parse("2026-08-27T00:00:00Z"),
            null,
            [],
            "0.7.0-dev");

    private static SignerRevocationRecord Revocation() =>
        new(
            AgentAccessReleaseTrustVersion.Schema,
            1,
            "agentaccess-release-authority",
            DateTimeOffset.Parse("2026-08-27T00:00:00Z"),
            ["agentaccess-production-1"],
            [],
            "KEY_COMPROMISE",
            ManifestSignatureAlgorithm.RsaSha256,
            Convert.ToBase64String([1, 2, 3]),
            Convert.ToBase64String([4, 5, 6]),
            DateTimeOffset.Parse("2026-08-27T00:00:00Z"));

    private static ReleasePromotionRecord Promotion(ReleasePromotionState state) =>
        new(
            AgentAccessReleaseTrustVersion.Schema,
            state,
            new string('a', 40),
            true,
            0,
            0,
            "0.7.0-dev",
            PackageArchitecture.X64,
            "agentaccess-0.7.0-dev-x64",
            Sha('A'),
            Sha('B'),
            Sha('C'),
            Sha('D'),
            ReleaseTrustValidators.RequiresProductionTrust(state)
                ? SigningProfile.Production
                : SigningProfile.Development,
            "agentaccess-production-1",
            Thumbprint('A'),
            ReleaseTrustValidators.RequiresTimestamp(state)
                ? Thumbprint('B')
                : null,
            ReleaseTrustValidators.RequiresTimestamp(state)
                ? DateTimeOffset.Parse("2026-08-27T00:00:00Z")
                : null,
            1,
            1,
            "0.6.0-dev.12",
            [new ReleasePromotionCheck("build", true, Sha('E'))],
            ["private-candidate"],
            ReleaseTrustValidators.RequiresOwnerApproval(state)
                ? "owner-approval-test"
                : null,
            DateTimeOffset.Parse("2026-08-27T00:00:00Z"));

    private static string Thumbprint(char value) => new(value, 40);
    private static string Sha(char value) => new(value, 64);
}
