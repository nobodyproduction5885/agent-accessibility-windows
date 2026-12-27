using System.Text.Json.Serialization;

namespace AgentAccess.Evaluation.Contracts;

public static class AgentAccessEvaluationVersion
{
    public const string Schema = "1.1";
    public const string WeightProfile = "1.0";
    public const int MaximumScenarios = 128;
    public const int MaximumApplications = 64;
    public const int MaximumFindings = 5_000;
    public const int MaximumRecommendations = 256;
    public const int MaximumAliasLength = 96;
    public const int MaximumIdentifierLength = 128;
    public const int MaximumTextEvidenceLength = 256;
    public const int MaximumEvidenceUnits = 10_000_000;
    public const long MaximumAggregateEvidenceUnits =
        2L * MaximumEvidenceUnits * MaximumScenarios;
}

public enum AccessibilityDimension
{
    Discoverability,
    Structure,
    Identity,
    StateValue,
    Actionability,
    FocusNavigation,
    Relationships,
    Observation,
    ProviderStability,
    PrivacySafety,
    TransportEquivalence
}

public enum EvaluationStatus
{
    NotEvaluated,
    Evaluated,
    Blocked
}

public enum EvaluationCollectionStatus
{
    NotEvaluated,
    Evaluated,
    Blocked
}

public enum EvaluationLimitationCode
{
    ApplicationUnavailable,
    WindowUnavailable,
    WindowAmbiguous,
    AuthorizationDenied,
    CaptureFailed,
    CaptureTimedOut,
    ObservationNotEvaluated,
    ActionNotEvaluated,
    TransportNotEvaluated,
    ProviderUnavailable,
    ApplicationIdentityUnavailable,
    EnvironmentBlocked
}

public enum EvaluationFindingSeverity
{
    Info,
    Warning,
    Error,
    Critical
}

public enum EvaluationFindingOrigin
{
    Application,
    AgentAccess,
    Environment,
    Evidence
}

public enum EvaluationFindingCode
{
    MissingAccessibleName,
    UnknownRole,
    FlatOrBrokenStructure,
    DuplicateIdentity,
    UnstableIdentity,
    MissingStateEvidence,
    MissingValueEvidence,
    InteractiveWithoutAction,
    ActionWithoutVerifiedResult,
    FocusSemanticsMissing,
    RelationshipSemanticsMissing,
    ObservationSilent,
    ObservationNoisyOrDropped,
    ObservationUnexpectedChange,
    ActionOutcomeUnknown,
    ActionUnexpectedlyDenied,
    ProviderFailure,
    ProviderTimeout,
    ProviderGenerationLost,
    TruncatedEvidence,
    InvalidBounds,
    CustomSurface,
    TransportMismatch,
    TransportPrivacyFailure,
    PasswordValueExposed,
    SemanticAdapterExhausted,
    EvidenceInsufficient
}

public enum AdapterRecommendationKind
{
    None,
    AgentAccessCorrection,
    ApplicationSemanticAdapter,
    LegacyAccessibilityAdapter,
    UnsupportedSurface,
    InsufficientEvidence,
    FallbackPerceptionCandidate
}

public enum ScoreComparisonKind
{
    NotComparable,
    Regression,
    Unchanged,
    Improvement
}

public enum ScenarioMutationPolicy
{
    ReadOnly,
    SampleTargetOnly
}

public sealed record EvaluationPrivacyPolicy(
    bool IncludeBoundedNonPasswordNames = false,
    bool IncludeBoundedNonPasswordValues = false,
    int MaximumTextLength = 0);

public sealed record EvaluationScenarioPlan(
    [property: JsonRequired] string ScenarioId,
    [property: JsonRequired] string ApplicationAlias,
    string? ApplicationFingerprint,
    [property: JsonRequired] ScenarioMutationPolicy MutationPolicy,
    [property: JsonRequired] IReadOnlyList<AccessibilityDimension> RequiredDimensions,
    int MaximumElements = 1_200,
    int MaximumDurationMs = 60_000);

public sealed record EvaluationPlan(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string PlanId,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string SourceCommitSha,
    string? SourcePackageId,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    [property: JsonRequired] EvaluationPrivacyPolicy Privacy,
    [property: JsonRequired] IReadOnlyList<EvaluationScenarioPlan> Scenarios);

public sealed record DimensionWeight(
    [property: JsonRequired] AccessibilityDimension Dimension,
    int Weight,
    int TargetEvidenceUnits);

public sealed record EvaluationWeightProfile(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string ProfileId,
    [property: JsonRequired] IReadOnlyList<DimensionWeight> Dimensions,
    int MinimumAggregateCoverage = 60,
    int MinimumComparableCoverage = 60,
    int RegressionThresholdPoints = 5,
    int MaximumFindings = 1_000);

public sealed record SnapshotEvaluationEvidence(
    int TotalElements,
    int EligibleNameElements,
    int NamedElements,
    int KnownRoleElements,
    int StructuredElements,
    int StableIdentityElements,
    int DuplicateIdentityElements,
    int StatefulElements,
    int StatefulEvidenceElements,
    int ValueEligibleElements,
    int ValueEvidenceElements,
    int InteractiveElements,
    int InteractiveWithActions,
    int FocusableElements,
    int FocusSemanticsElements,
    int RelationshipEligibleElements,
    int RelationshipEvidenceElements,
    int CustomSurfaceElements,
    int EmptyBoundsElements,
    int PasswordElements,
    int PasswordValueExposureCount,
    int LegacyAccessibilitySignalElements,
    bool Truncated);

public sealed record ObservationEvaluationEvidence(
    long SignalsReceived,
    long SignalsCoalesced,
    long SignalsDropped,
    long CapturesAttempted,
    long CapturesSucceeded,
    long CapturesFailed,
    long CapturesTimedOut,
    long ExpectedSemanticChanges,
    long ObservedSemanticChanges,
    long UnexpectedSemanticChanges,
    long ProviderGenerationLosses);

public sealed record ActionEvaluationEvidence(
    int ActionsEligible,
    int ActionsAttempted,
    int ActionsSucceeded,
    int ActionsVerified,
    int ActionsUnknownOutcome,
    int ActionsUnexpectedlyDenied);

public sealed record ProviderEvaluationEvidence(
    int RequestsAttempted,
    int RequestsSucceeded,
    int Failures,
    int Timeouts,
    int Restarts,
    int GenerationLosses,
    bool FinalHealthy);

public sealed record TransportEvaluationEvidence(
    int OperationsCompared,
    int EquivalentOperations,
    int CorrelationFailures,
    int PrivacyFailures);

public sealed record ScenarioEvaluationEvidence(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string ScenarioId,
    [property: JsonRequired] string ApplicationAlias,
    string? ApplicationFingerprint,
    [property: JsonRequired] ScenarioMutationPolicy MutationPolicy,
    [property: JsonRequired] EvaluationCollectionStatus CollectionStatus,
    string? ApplicationVersionClass,
    string? EnvironmentClass,
    [property: JsonRequired] IReadOnlyList<AccessibilityDimension> RequiredDimensions,
    [property: JsonRequired] IReadOnlyList<EvaluationLimitationCode> Limitations,
    [property: JsonRequired] SnapshotEvaluationEvidence Snapshot,
    ObservationEvaluationEvidence? Observation = null,
    ActionEvaluationEvidence? Action = null,
    ProviderEvaluationEvidence? Provider = null,
    TransportEvaluationEvidence? Transport = null,
    int DurationMs = 0);

public sealed record EvaluationRunEvidence(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string RunId,
    [property: JsonRequired] string PlanId,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string SourceCommitSha,
    string? SourcePackageId,
    [property: JsonRequired] DateTimeOffset StartedAtUtc,
    [property: JsonRequired] DateTimeOffset CompletedAtUtc,
    [property: JsonRequired] IReadOnlyList<ScenarioEvaluationEvidence> Scenarios);

public sealed record DimensionScorecard(
    [property: JsonRequired] AccessibilityDimension Dimension,
    [property: JsonRequired] EvaluationStatus Status,
    int? Score,
    int Coverage,
    int Confidence,
    int Weight,
    long EligibleUnits,
    long PassedUnits,
    string? EvidenceCode = null);

public sealed record EvaluationFinding(
    [property: JsonRequired] string FindingId,
    [property: JsonRequired] EvaluationFindingCode Code,
    [property: JsonRequired] EvaluationFindingSeverity Severity,
    [property: JsonRequired] EvaluationFindingOrigin Origin,
    [property: JsonRequired] AccessibilityDimension Dimension,
    [property: JsonRequired] string ApplicationAlias,
    [property: JsonRequired] string ScenarioId,
    long EvidenceCount,
    long EligibleCount,
    bool ReleaseBlocking = false);

public sealed record ScenarioScorecard(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string ScenarioId,
    [property: JsonRequired] string ApplicationAlias,
    string? ApplicationFingerprint,
    [property: JsonRequired] EvaluationCollectionStatus CollectionStatus,
    string? ApplicationVersionClass,
    string? EnvironmentClass,
    [property: JsonRequired] IReadOnlyList<EvaluationLimitationCode> Limitations,
    [property: JsonRequired] EvaluationStatus Status,
    int? Score,
    int Coverage,
    int Confidence,
    bool HasCriticalFinding,
    [property: JsonRequired] IReadOnlyList<DimensionScorecard> Dimensions,
    [property: JsonRequired] IReadOnlyList<EvaluationFinding> Findings);

public sealed record ApplicationScorecard(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string ApplicationAlias,
    string? ApplicationFingerprint,
    [property: JsonRequired] EvaluationCollectionStatus CollectionStatus,
    string? ApplicationVersionClass,
    string? EnvironmentClass,
    [property: JsonRequired] IReadOnlyList<EvaluationLimitationCode> Limitations,
    [property: JsonRequired] EvaluationStatus Status,
    int? Score,
    int Coverage,
    int Confidence,
    bool HasCriticalFinding,
    [property: JsonRequired] IReadOnlyList<string> ScenarioIds,
    [property: JsonRequired] IReadOnlyList<DimensionScorecard> Dimensions,
    [property: JsonRequired] IReadOnlyList<EvaluationFinding> Findings);

public sealed record AdapterRecommendation(
    [property: JsonRequired] string RecommendationId,
    [property: JsonRequired] string ApplicationAlias,
    [property: JsonRequired] AdapterRecommendationKind Kind,
    int Priority,
    int? ExpectedScoreImpact,
    bool RequiresOwnerDecision,
    [property: JsonRequired] IReadOnlyList<EvaluationFindingCode> FindingCodes);

public sealed record EvaluationRunReport(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string RunId,
    [property: JsonRequired] string PlanId,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] string SourceCommitSha,
    string? SourcePackageId,
    [property: JsonRequired] DateTimeOffset CompletedAtUtc,
    [property: JsonRequired] EvaluationStatus Status,
    int? Score,
    int Coverage,
    int Confidence,
    bool HasCriticalFinding,
    [property: JsonRequired] IReadOnlyList<ScenarioScorecard> Scenarios,
    [property: JsonRequired] IReadOnlyList<ApplicationScorecard> Applications,
    [property: JsonRequired] IReadOnlyList<AdapterRecommendation> Recommendations);

public sealed record DimensionScoreDelta(
    [property: JsonRequired] AccessibilityDimension Dimension,
    int? BaselineScore,
    int? CandidateScore,
    int? ScoreDelta,
    int CoverageDelta,
    [property: JsonRequired] ScoreComparisonKind Classification);

public sealed record EvaluationComparison(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string BaselineRunId,
    [property: JsonRequired] string CandidateRunId,
    [property: JsonRequired] string WeightProfileId,
    [property: JsonRequired] ScoreComparisonKind Classification,
    int? ScoreDelta,
    int CoverageDelta,
    int ConfidenceDelta,
    [property: JsonRequired] IReadOnlyList<DimensionScoreDelta> Dimensions,
    [property: JsonRequired] IReadOnlyList<EvaluationFindingCode> NewFindings,
    [property: JsonRequired] IReadOnlyList<EvaluationFindingCode> ResolvedFindings,
    [property: JsonRequired] IReadOnlyList<string> NewFindingIds,
    [property: JsonRequired] IReadOnlyList<string> ResolvedFindingIds);
