using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

internal static class ReleasePromotionEvaluatorTests
{
    private static readonly DateTimeOffset Timestamp =
        DateTimeOffset.Parse("2026-08-27T00:00:00Z");

    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("promotion evaluator accepts exact development evidence", DevelopmentAccepted),
            new("promotion evaluator rejects dirty and divergent evidence", SourceStateRejected),
            new("promotion evaluator rejects mixed source", MixedSourceRejected),
            new("promotion evaluator rejects changed package", ChangedPackageRejected),
            new("promotion evaluator rejects mixed signer", MixedSignerRejected),
            new("promotion evaluator rejects development trust for production", DevelopmentTrustRejected),
            new("promotion evaluator rejects missing production trust", ProductionTrustRequired),
            new("promotion evaluator rejects mismatched timestamp", TimestampMismatchRejected),
            new("promotion evaluator requires named verified checks", RequiredChecksEnforced),
            new("promotion evaluator accepts composed production trust", ProductionAccepted)
        ]);
    }

    private static Task DevelopmentAccepted()
    {
        var record = Record(ReleasePromotionState.DevelopmentSigned);
        var result = ReleasePromotionEvaluator.Evaluate(
            record,
            Evidence(record));
        TestAssert.Equal("RELEASE_PROMOTION_DEVELOPMENT_ONLY", result.Code);
        return Task.CompletedTask;
    }

    private static Task SourceStateRejected()
    {
        var record = Record(ReleasePromotionState.DevelopmentSigned);
        TestAssert.Code(
            "RELEASE_PROMOTION_SOURCE_DIRTY",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with { SourceTreeClean = false }));
        TestAssert.Code(
            "RELEASE_PROMOTION_SOURCE_DIVERGENT",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with { BranchAheadCount = 1 }));
        return Task.CompletedTask;
    }

    private static Task MixedSourceRejected()
    {
        var record = Record(ReleasePromotionState.DevelopmentSigned);
        TestAssert.Code(
            "RELEASE_PROMOTION_MIXED_SOURCE",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with { SourceCommitSha = new string('f', 40) }));
        return Task.CompletedTask;
    }

    private static Task ChangedPackageRejected()
    {
        var record = Record(ReleasePromotionState.DevelopmentSigned);
        TestAssert.Code(
            "RELEASE_PROMOTION_PACKAGE_CHANGED",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with { ArchiveSha256 = Sha('f') }));
        return Task.CompletedTask;
    }

    private static Task MixedSignerRejected()
    {
        var record = Record(ReleasePromotionState.DevelopmentSigned);
        TestAssert.Code(
            "RELEASE_PROMOTION_MIXED_SIGNER",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with
                {
                    SignerCertificateThumbprint = Thumbprint('f')
                }));
        return Task.CompletedTask;
    }

    private static Task DevelopmentTrustRejected()
    {
        var record = Record(ReleasePromotionState.ProductionSigned);
        TestAssert.Code(
            "RELEASE_PROMOTION_DEVELOPMENT_TRUST_REJECTED",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with
                {
                    SignerProfile = SigningProfile.Development,
                    ProductionTrustDecision = null
                }));
        return Task.CompletedTask;
    }

    private static Task ProductionTrustRequired()
    {
        var record = Record(ReleasePromotionState.ProductionSigned);
        TestAssert.Code(
            "RELEASE_PROMOTION_PRODUCTION_TRUST_MISSING",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with { ProductionTrustDecision = null }));
        return Task.CompletedTask;
    }

    private static Task TimestampMismatchRejected()
    {
        var record = Record(ReleasePromotionState.ProductionSigned);
        TestAssert.Code(
            "RELEASE_PROMOTION_TIMESTAMP_MISMATCH",
            () => ReleasePromotionEvaluator.Evaluate(
                record,
                Evidence(record) with { TimestampUtc = Timestamp.AddSeconds(1) }));
        return Task.CompletedTask;
    }

    private static Task RequiredChecksEnforced()
    {
        var record = Record(ReleasePromotionState.Verified) with
        {
            Checks = [new ReleasePromotionCheck("releaseBuild", true)]
        };
        TestAssert.Code(
            "RELEASE_PROMOTION_REQUIRED_CHECK_MISSING",
            () => ReleasePromotionEvaluator.Evaluate(record, Evidence(record)));
        return Task.CompletedTask;
    }

    private static Task ProductionAccepted()
    {
        var record = Record(ReleasePromotionState.Verified);
        var result = ReleasePromotionEvaluator.Evaluate(
            record,
            Evidence(record));
        TestAssert.Equal("RELEASE_TRUST_PRODUCTION_ACCEPTED", result.Code);
        return Task.CompletedTask;
    }

    private static ReleasePromotionRecord Record(ReleasePromotionState state)
    {
        var production = ReleaseTrustValidators.RequiresProductionTrust(state);
        var timestamped = ReleaseTrustValidators.RequiresTimestamp(state);
        return new ReleasePromotionRecord(
            AgentAccessReleaseTrustVersion.Schema,
            state,
            new string('a', 40),
            true,
            0,
            0,
            "0.7.0-dev",
            PackageArchitecture.X64,
            "agentaccess-0.7.0-dev-x64",
            Sha('a'),
            Sha('b'),
            Sha('c'),
            Sha('d'),
            production ? SigningProfile.Production : SigningProfile.Development,
            "agentaccess-production-1",
            Thumbprint('a'),
            timestamped ? Thumbprint('b') : null,
            timestamped ? Timestamp : null,
            1,
            1,
            "0.6.0-dev.12",
            ReleasePromotionEvaluator.RequiredVerifiedChecks
                .Select(name => new ReleasePromotionCheck(name, true, Sha('e')))
                .ToArray(),
            ["private-candidate"],
            ReleaseTrustValidators.RequiresOwnerApproval(state)
                ? "owner-approval-test"
                : null,
            Timestamp);
    }

    private static ReleasePromotionEvidence Evidence(
        ReleasePromotionRecord record) =>
        new(
            record.SourceCommitSha,
            record.SourceTreeClean,
            record.BranchAheadCount,
            record.BranchBehindCount,
            record.ProductVersion,
            record.Architecture,
            record.PackageId,
            record.ArchiveSha256,
            record.ManifestSha256,
            record.SbomSha256,
            record.ProvenanceSha256,
            record.SignerProfile,
            record.SignerPolicyId,
            record.SignerCertificateThumbprint,
            record.TimestampSignerCertificateThumbprint,
            record.TimestampUtc,
            record.CompatibilityVersion,
            record.StateMigrationVersion,
            record.MinimumRollbackVersion,
            ReleaseTrustValidators.RequiresProductionTrust(record.State)
                ? new ReleaseTrustDecision(
                    true,
                    "RELEASE_TRUST_PRODUCTION_ACCEPTED",
                    record.SignerPolicyId,
                    record.SignerCertificateThumbprint,
                    record.TimestampUtc,
                    1)
                : null);

    private static string Thumbprint(char value) => new(value, 40);
    private static string Sha(char value) => new(value, 64);
}
