using System.Text.Json.Serialization;

namespace AgentAccess.Evaluation.Contracts;

public static class AgentAccessMatrixVersion
{
    public const string Schema = "1.1";
    public const string RecipeCatalog = "1.0";
    public const string SufficiencyProfile = "1.0";
    public const int MaximumApplications = 16;
    public const int MaximumAttemptsPerApplication = 8;
    public const int MaximumTotalAttempts =
        MaximumApplications * MaximumAttemptsPerApplication;
    public const int MaximumFailuresPerAttempt = 16;
    public const int MaximumFindingFrequencies = 256;
    public const int MaximumDurationMs = 15 * 60 * 1000;
}

public enum MatrixApplicationTarget
{
    SampleTarget,
    Notepad,
    FileExplorer,
    WindowsSettings,
    Edge,
    VsCode,
    GitHubDesktop,
    Calculator
}

public enum MatrixActivationMode
{
    AttachOnly,
    FixedExecutable,
    FixedShellTarget,
    FixedPackagedApplication
}

public enum MatrixOwnershipPolicy
{
    NeverOwnExisting,
    OwnLaunchedProcessOnly
}

public enum MatrixAttemptStage
{
    Planned,
    Availability,
    Activation,
    TargetSelection,
    Evaluation,
    Cleanup,
    Completed
}

public enum MatrixAttemptStatus
{
    NotRun,
    Evaluated,
    Blocked,
    Failed
}

public enum MatrixFailureCode
{
    ApplicationUnavailable,
    ActivationDenied,
    ActivationFailed,
    ActivationTimedOut,
    ExistingTargetForbidden,
    WindowUnavailable,
    WindowAmbiguous,
    ApplicationIdentityUnavailable,
    EvaluationFailed,
    EvaluationTimedOut,
    CleanupFailed,
    FingerprintDrift,
    EnvironmentBlocked
}

public enum MatrixEvidenceSufficiency
{
    NotEvaluated,
    Insufficient,
    Sufficient,
    Blocked
}

public enum MatrixDecisionKind
{
    InsufficientEvidence,
    EnvironmentalBlocker,
    NoAdapter,
    AgentAccessCorrection,
    ApplicationSemanticAdapter,
    LegacyAccessibilityAdapter,
    UnsupportedSurface,
    FallbackPerceptionCandidate
}

public sealed record MatrixApplicationRecipe(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string CatalogVersion,
    [property: JsonRequired] string RecipeId,
    [property: JsonRequired] string ApplicationAlias,
    [property: JsonRequired] MatrixApplicationTarget Target,
    [property: JsonRequired] MatrixActivationMode ActivationMode,
    [property: JsonRequired] MatrixOwnershipPolicy OwnershipPolicy,
    bool AllowAttachToExisting,
    bool AllowLaunch,
    bool AllowMutation,
    int ReadyTimeoutMs = 30_000,
    int ShutdownTimeoutMs = 10_000);

public sealed record MatrixApplicationPlan(
    [property: JsonRequired] string RecipeId,
    [property: JsonRequired] string ApplicationAlias,
    int WarmupAttempts = 1,
    int MeasuredAttempts = 3,
    int MaximumAttempts = 5,
    int PerAttemptTimeoutMs = 120_000);

public sealed record MatrixPlan(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string PlanId,
    [property: JsonRequired] string SourceCommitSha,
    string? SourcePackageId,
    [property: JsonRequired] string EvaluationSchemaVersion,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string RecipeCatalogVersion,
    [property: JsonRequired] string SufficiencyProfileId,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    [property: JsonRequired] IReadOnlyList<MatrixApplicationPlan> Applications);

public sealed record MatrixSufficiencyProfile(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string ProfileId,
    int MinimumMeasuredAttempts = 3,
    int MinimumEvaluatedAttempts = 2,
    int MinimumMedianCoverage = 60,
    int MinimumConfidence = 40,
    int MaximumScoreRange = 15,
    int MaximumDimensionRange = 20,
    bool RequireStableFingerprint = true,
    bool AllowCriticalFindings = false,
    int MaximumCleanupFailures = 0);

public sealed record MatrixAttemptRecord(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string MatrixRunId,
    [property: JsonRequired] string AttemptId,
    [property: JsonRequired] string RecipeId,
    [property: JsonRequired] string ApplicationAlias,
    int AttemptNumber,
    bool Warmup,
    [property: JsonRequired] MatrixAttemptStatus Status,
    [property: JsonRequired] MatrixAttemptStage FinalStage,
    [property: JsonRequired] DateTimeOffset StartedAtUtc,
    [property: JsonRequired] DateTimeOffset CompletedAtUtc,
    bool AttachedToExisting,
    bool OwnedTarget,
    bool CleanupSucceeded,
    string? EvaluationRunId,
    ApplicationScorecard? Application,
    AdapterRecommendation? Recommendation,
    [property: JsonRequired] IReadOnlyList<MatrixFailureCode> Failures,
    int DurationMs);

public sealed record MatrixAttemptEnvelope(
    string? PreviousAttemptHash,
    [property: JsonRequired] string AttemptHash,
    [property: JsonRequired] MatrixAttemptRecord Attempt);

public sealed record MatrixAttemptLedger(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string MatrixRunId,
    [property: JsonRequired] string MatrixPlanId,
    [property: JsonRequired] string SourceCommitSha,
    string? SourcePackageId,
    [property: JsonRequired] string EvaluationSchemaVersion,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string RecipeCatalogVersion,
    [property: JsonRequired] string SufficiencyProfileId,
    [property: JsonRequired] string MatrixPlanHash,
    [property: JsonRequired] string SufficiencyProfileHash,
    [property: JsonRequired] IReadOnlyList<MatrixAttemptEnvelope> Entries);

public sealed record MatrixMetricDistribution(
    int Count,
    int? Minimum,
    int? Median,
    int? Maximum,
    int? Range);

public sealed record MatrixDimensionDistribution(
    [property: JsonRequired] AccessibilityDimension Dimension,
    [property: JsonRequired] MatrixMetricDistribution Score,
    [property: JsonRequired] MatrixMetricDistribution Coverage,
    [property: JsonRequired] MatrixMetricDistribution Confidence);

public sealed record MatrixFindingFrequency(
    [property: JsonRequired] EvaluationFindingCode Code,
    [property: JsonRequired] EvaluationFindingOrigin Origin,
    [property: JsonRequired] EvaluationFindingSeverity MaximumSeverity,
    int AttemptCount,
    int EvaluatedAttemptCount,
    bool Persistent,
    bool Intermittent);

public sealed record MatrixDecision(
    [property: JsonRequired] MatrixDecisionKind Kind,
    int Priority,
    bool EvidenceSufficient,
    bool RequiresOwnerDecision,
    [property: JsonRequired] string RationaleCode,
    [property: JsonRequired] IReadOnlyList<EvaluationFindingCode> PersistentFindingCodes);

public sealed record MatrixApplicationSummary(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string RecipeId,
    [property: JsonRequired] string ApplicationAlias,
    [property: JsonRequired] MatrixEvidenceSufficiency Sufficiency,
    int WarmupAttempts,
    int MeasuredAttempts,
    int EvaluatedAttempts,
    int BlockedAttempts,
    int FailedAttempts,
    int CleanupFailures,
    string? StableApplicationFingerprint,
    bool FingerprintStable,
    [property: JsonRequired] MatrixMetricDistribution Score,
    [property: JsonRequired] MatrixMetricDistribution Coverage,
    [property: JsonRequired] MatrixMetricDistribution Confidence,
    [property: JsonRequired] IReadOnlyList<MatrixDimensionDistribution> Dimensions,
    [property: JsonRequired] IReadOnlyList<MatrixFindingFrequency> Findings,
    [property: JsonRequired] IReadOnlyList<MatrixFailureCode> Failures,
    [property: JsonRequired] MatrixDecision Decision);

public sealed record MatrixRunSummary(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string MatrixRunId,
    [property: JsonRequired] string MatrixPlanId,
    [property: JsonRequired] string SourceCommitSha,
    string? SourcePackageId,
    [property: JsonRequired] string EvaluationSchemaVersion,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string RecipeCatalogVersion,
    [property: JsonRequired] string SufficiencyProfileId,
    [property: JsonRequired] string MatrixPlanHash,
    [property: JsonRequired] string SufficiencyProfileHash,
    [property: JsonRequired] string AttemptSetHash,
    [property: JsonRequired] DateTimeOffset StartedAtUtc,
    [property: JsonRequired] DateTimeOffset CompletedAtUtc,
    [property: JsonRequired] IReadOnlyList<MatrixApplicationSummary> Applications);

public sealed record MatrixDimensionComparison(
    [property: JsonRequired] AccessibilityDimension Dimension,
    int? BaselineMedianScore,
    int? CandidateMedianScore,
    int? MedianScoreDelta,
    int? ScoreRangeDelta,
    int? MedianCoverageDelta,
    int? MinimumConfidenceDelta,
    [property: JsonRequired] ScoreComparisonKind Classification);

public sealed record MatrixFindingIdentity(
    [property: JsonRequired] EvaluationFindingCode Code,
    [property: JsonRequired] EvaluationFindingOrigin Origin,
    [property: JsonRequired] EvaluationFindingSeverity MaximumSeverity);

public sealed record MatrixApplicationComparison(
    [property: JsonRequired] string ApplicationAlias,
    [property: JsonRequired] ScoreComparisonKind Classification,
    int? MedianScoreDelta,
    int MedianCoverageDelta,
    int MinimumConfidenceDelta,
    [property: JsonRequired] IReadOnlyList<EvaluationFindingCode> NewPersistentFindings,
    [property: JsonRequired] IReadOnlyList<EvaluationFindingCode> ResolvedPersistentFindings,
    [property: JsonRequired] IReadOnlyList<MatrixDimensionComparison> Dimensions,
    [property: JsonRequired] IReadOnlyList<MatrixFindingIdentity> NewFindingIdentities,
    [property: JsonRequired] IReadOnlyList<MatrixFindingIdentity> ResolvedFindingIdentities);

public sealed record MatrixComparison(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string BaselineMatrixRunId,
    [property: JsonRequired] string CandidateMatrixRunId,
    [property: JsonRequired] string SufficiencyProfileId,
    [property: JsonRequired] string BaselineAttemptSetHash,
    [property: JsonRequired] string CandidateAttemptSetHash,
    [property: JsonRequired] ScoreComparisonKind Classification,
    [property: JsonRequired] IReadOnlyList<MatrixApplicationComparison> Applications);
