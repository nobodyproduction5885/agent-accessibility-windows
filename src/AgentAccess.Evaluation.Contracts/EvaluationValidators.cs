using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentAccess.Evaluation.Contracts;

public static partial class EvaluationValidators
{
    public static void ValidatePlan(EvaluationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!string.Equals(
                plan.SchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !IsIdentifier(plan.PlanId)
            || !IsIdentifier(plan.WeightProfileId)
            || !IsCommitSha(plan.SourceCommitSha)
            || plan.SourcePackageId is not null
                && !IsIdentifier(plan.SourcePackageId)
            || plan.Scenarios is null
            || plan.Scenarios.Count is < 1
                or > AgentAccessEvaluationVersion.MaximumScenarios)
        {
            throw Failure("EVALUATION_PLAN_INVALID");
        }

        ValidatePrivacy(plan.Privacy);
        var scenarioIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scenario in plan.Scenarios)
        {
            ValidateScenarioPlan(scenario);
            if (!scenarioIds.Add(scenario.ScenarioId))
            {
                throw Failure("EVALUATION_SCENARIO_DUPLICATE");
            }
        }
        ValidateApplicationFingerprints(plan.Scenarios.Select(value =>
            (value.ApplicationAlias, value.ApplicationFingerprint)));
    }

    public static void ValidateWeightProfile(EvaluationWeightProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var expectedDimensions = Enum.GetValues<AccessibilityDimension>();
        if (!string.Equals(
                profile.SchemaVersion,
                AgentAccessEvaluationVersion.WeightProfile,
                StringComparison.Ordinal)
            || !IsIdentifier(profile.ProfileId)
            || profile.Dimensions is null
            || profile.Dimensions.Count != expectedDimensions.Length
            || profile.MinimumAggregateCoverage is < 1 or > 100
            || profile.MinimumComparableCoverage is < 1 or > 100
            || profile.RegressionThresholdPoints is < 1 or > 50
            || profile.MaximumFindings is < 1
                or > AgentAccessEvaluationVersion.MaximumFindings)
        {
            throw Failure("EVALUATION_WEIGHT_PROFILE_INVALID");
        }

        var dimensions = new HashSet<AccessibilityDimension>();
        var totalWeight = 0;
        foreach (var item in profile.Dimensions)
        {
            if (item is null
                || !Enum.IsDefined(item.Dimension)
                || item.Weight is < 1 or > 100
                || item.TargetEvidenceUnits is < 1
                    or > AgentAccessEvaluationVersion.MaximumEvidenceUnits
                || !dimensions.Add(item.Dimension))
            {
                throw Failure("EVALUATION_WEIGHT_PROFILE_INVALID");
            }
            totalWeight = checked(totalWeight + item.Weight);
        }
        if (totalWeight != 100
            || expectedDimensions.Any(value => !dimensions.Contains(value)))
        {
            throw Failure("EVALUATION_WEIGHT_PROFILE_INVALID");
        }
    }

    public static void ValidateRunEvidence(EvaluationRunEvidence run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (!string.Equals(
                run.SchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !IsIdentifier(run.RunId)
            || !IsIdentifier(run.PlanId)
            || !IsIdentifier(run.WeightProfileId)
            || !IsCommitSha(run.SourceCommitSha)
            || run.SourcePackageId is not null
                && !IsIdentifier(run.SourcePackageId)
            || run.CompletedAtUtc < run.StartedAtUtc
            || run.Scenarios is null
            || run.Scenarios.Count is < 1
                or > AgentAccessEvaluationVersion.MaximumScenarios)
        {
            throw Failure("EVALUATION_RUN_INVALID");
        }

        var scenarioIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scenario in run.Scenarios)
        {
            ValidateScenarioEvidence(scenario);
            if (!scenarioIds.Add(scenario.ScenarioId))
            {
                throw Failure("EVALUATION_SCENARIO_DUPLICATE");
            }
        }
        ValidateApplicationFingerprints(run.Scenarios.Select(value =>
            (value.ApplicationAlias, value.ApplicationFingerprint)));
    }

    public static void ValidateScenarioEvidence(
        ScenarioEvaluationEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (!string.Equals(
                evidence.SchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !IsIdentifier(evidence.ScenarioId)
            || !IsAlias(evidence.ApplicationAlias)
            || evidence.ApplicationFingerprint is not null
                && !IsSha256(evidence.ApplicationFingerprint)
            || !Enum.IsDefined(evidence.MutationPolicy)
            || !Enum.IsDefined(evidence.CollectionStatus)
            || evidence.ApplicationVersionClass is not null
                && !IsIdentifier(evidence.ApplicationVersionClass)
            || evidence.EnvironmentClass is not null
                && !IsIdentifier(evidence.EnvironmentClass)
            || evidence.RequiredDimensions is null
            || evidence.RequiredDimensions.Count is < 1
                or > 32
            || evidence.RequiredDimensions.Distinct().Count()
                != evidence.RequiredDimensions.Count
            || evidence.RequiredDimensions.Any(value => !Enum.IsDefined(value))
            || evidence.Limitations is null
            || evidence.Limitations.Count > 32
            || evidence.Limitations.Distinct().Count()
                != evidence.Limitations.Count
            || evidence.Limitations.Any(value => !Enum.IsDefined(value))
            || evidence.DurationMs is < 0 or > 86_400_000)
        {
            throw Failure("EVALUATION_SCENARIO_INVALID");
        }

        ValidateSnapshot(evidence.Snapshot);
        if (evidence.Observation is not null)
        {
            ValidateObservation(evidence.Observation);
        }
        if (evidence.Action is not null)
        {
            ValidateAction(evidence.Action);
            if (evidence.MutationPolicy == ScenarioMutationPolicy.ReadOnly
                && evidence.Action.ActionsAttempted > 0)
            {
                throw Failure("EVALUATION_READ_ONLY_MUTATION_REJECTED");
            }
        }
        if (evidence.Provider is not null)
        {
            ValidateProvider(evidence.Provider);
        }
        if (evidence.Transport is not null)
        {
            ValidateTransport(evidence.Transport);
        }

        if (evidence.CollectionStatus != EvaluationCollectionStatus.Evaluated
            && (evidence.Limitations.Count == 0
                || !IsEmptySnapshot(evidence.Snapshot)
                || evidence.Observation is not null
                || evidence.Action is not null
                || evidence.Transport is not null))
        {
            throw Failure("EVALUATION_UNEVALUATED_EVIDENCE_INVALID");
        }
    }

    public static void ValidateRunReport(EvaluationRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!string.Equals(
                report.SchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !IsIdentifier(report.RunId)
            || !IsIdentifier(report.PlanId)
            || !IsIdentifier(report.WeightProfileId)
            || !IsCommitSha(report.SourceCommitSha)
            || report.SourcePackageId is not null
                && !IsIdentifier(report.SourcePackageId)
            || !Enum.IsDefined(report.Status)
            || !IsPercent(report.Score)
            || !IsPercent(report.Coverage)
            || !IsPercent(report.Confidence)
            || report.Scenarios is null
            || report.Scenarios.Count is < 1
                or > AgentAccessEvaluationVersion.MaximumScenarios
            || report.Applications is null
            || report.Applications.Count is < 1
                or > AgentAccessEvaluationVersion.MaximumApplications
            || report.Recommendations is null
            || report.Recommendations.Count
                > AgentAccessEvaluationVersion.MaximumRecommendations)
        {
            throw Failure("EVALUATION_REPORT_INVALID");
        }

        var scenarioIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scenario in report.Scenarios)
        {
            ValidateScenarioScorecard(scenario, report.WeightProfileId);
            if (!scenarioIds.Add(scenario.ScenarioId))
            {
                throw Failure("EVALUATION_REPORT_SCENARIO_DUPLICATE");
            }
        }
        EnsureOrdered(
            report.Scenarios,
            value => $"{value.ApplicationAlias}\0{value.ScenarioId}",
            "EVALUATION_REPORT_ORDER_INVALID");

        var applicationAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var application in report.Applications)
        {
            ValidateApplicationScorecard(application, report.WeightProfileId);
            if (!applicationAliases.Add(application.ApplicationAlias))
            {
                throw Failure("EVALUATION_REPORT_APPLICATION_DUPLICATE");
            }

            var scenarios = report.Scenarios.Where(value => string.Equals(
                    value.ApplicationAlias,
                    application.ApplicationAlias,
                    StringComparison.Ordinal))
                .ToArray();
            if (scenarios.Length == 0
                || !application.ScenarioIds.SequenceEqual(
                    scenarios.Select(value => value.ScenarioId)
                        .Order(StringComparer.Ordinal),
                    StringComparer.Ordinal))
            {
                throw Failure("EVALUATION_REPORT_APPLICATION_SCENARIOS_INVALID");
            }

            var fingerprints = scenarios
                .Select(value => value.ApplicationFingerprint)
                .Where(value => value is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var expectedFingerprint = fingerprints.Length == 1
                ? fingerprints[0]
                : null;
            if (!string.Equals(
                    application.ApplicationFingerprint,
                    expectedFingerprint,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw Failure("EVALUATION_REPORT_FINGERPRINT_INVALID");
            }

            var scenarioFindingIds = scenarios
                .SelectMany(value => value.Findings)
                .Select(value => value.FindingId)
                .ToHashSet(StringComparer.Ordinal);
            if (application.Findings.Any(value =>
                    !scenarioFindingIds.Contains(value.FindingId)))
            {
                throw Failure("EVALUATION_REPORT_FINDING_SCOPE_INVALID");
            }
        }
        EnsureOrdered(
            report.Applications,
            value => value.ApplicationAlias,
            "EVALUATION_REPORT_ORDER_INVALID");

        var recommendationAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var recommendation in report.Recommendations)
        {
            ValidateRecommendation(recommendation);
            if (!applicationAliases.Contains(recommendation.ApplicationAlias)
                || !recommendationAliases.Add(recommendation.ApplicationAlias))
            {
                throw Failure("EVALUATION_RECOMMENDATION_SCOPE_INVALID");
            }
        }
        if (recommendationAliases.Count != applicationAliases.Count)
        {
            throw Failure("EVALUATION_RECOMMENDATION_SCOPE_INVALID");
        }
        EnsureRecommendationOrder(report.Recommendations);

        var critical = report.Scenarios.Any(value => value.HasCriticalFinding);
        if (report.HasCriticalFinding != critical)
        {
            throw Failure("EVALUATION_REPORT_CRITICAL_INVALID");
        }
        ValidateAggregate(
            report.Status,
            report.Score,
            report.Coverage,
            report.Confidence,
            report.HasCriticalFinding,
            report.Applications.SelectMany(value => value.Dimensions)
                .GroupBy(value => value.Dimension)
                .Select(group => group.First())
                .ToArray(),
            validateExactAggregate: false);
    }

    public static void ValidateComparison(EvaluationComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        if (!string.Equals(
                comparison.SchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !IsIdentifier(comparison.BaselineRunId)
            || !IsIdentifier(comparison.CandidateRunId)
            || !IsIdentifier(comparison.WeightProfileId)
            || !Enum.IsDefined(comparison.Classification)
            || comparison.ScoreDelta is < -100 or > 100
            || comparison.CoverageDelta is < -100 or > 100
            || comparison.ConfidenceDelta is < -100 or > 100
            || comparison.Dimensions is null
            || comparison.NewFindings is null
            || comparison.ResolvedFindings is null
            || comparison.NewFindingIds is null
            || comparison.ResolvedFindingIds is null)
        {
            throw Failure("EVALUATION_COMPARISON_INVALID");
        }

        var expectedDimensions = Enum.GetValues<AccessibilityDimension>();
        if (comparison.Dimensions.Count != expectedDimensions.Length
            || !comparison.Dimensions.Select(value => value.Dimension)
                .SequenceEqual(expectedDimensions))
        {
            throw Failure("EVALUATION_COMPARISON_DIMENSIONS_INVALID");
        }
        foreach (var dimension in comparison.Dimensions)
        {
            if (!Enum.IsDefined(dimension.Dimension)
                || !IsPercent(dimension.BaselineScore)
                || !IsPercent(dimension.CandidateScore)
                || dimension.ScoreDelta is < -100 or > 100
                || dimension.CoverageDelta is < -100 or > 100
                || !Enum.IsDefined(dimension.Classification)
                || dimension.ScoreDelta
                    != Difference(dimension.BaselineScore, dimension.CandidateScore))
            {
                throw Failure("EVALUATION_COMPARISON_DIMENSIONS_INVALID");
            }
        }
        ValidateDistinctOrderedEnums(comparison.NewFindings);
        ValidateDistinctOrderedEnums(comparison.ResolvedFindings);
        ValidateFindingIds(comparison.NewFindingIds);
        ValidateFindingIds(comparison.ResolvedFindingIds);
        if (comparison.Classification == ScoreComparisonKind.NotComparable
            && (comparison.ScoreDelta is not null
                || comparison.Dimensions.Any(value =>
                    value.Classification != ScoreComparisonKind.NotComparable)))
        {
            throw Failure("EVALUATION_COMPARISON_NOT_COMPARABLE_INVALID");
        }
    }

    private static void ValidateScenarioScorecard(
        ScenarioScorecard scorecard,
        string reportProfileId)
    {
        ArgumentNullException.ThrowIfNull(scorecard);
        if (!string.Equals(
                scorecard.SchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !string.Equals(
                scorecard.WeightProfileId,
                reportProfileId,
                StringComparison.Ordinal)
            || !IsIdentifier(scorecard.ScenarioId)
            || !IsAlias(scorecard.ApplicationAlias)
            || scorecard.ApplicationFingerprint is not null
                && !IsSha256(scorecard.ApplicationFingerprint)
            || !Enum.IsDefined(scorecard.CollectionStatus)
            || scorecard.ApplicationVersionClass is not null
                && !IsIdentifier(scorecard.ApplicationVersionClass)
            || scorecard.EnvironmentClass is not null
                && !IsIdentifier(scorecard.EnvironmentClass)
            || !AreLimitationsValid(scorecard.Limitations)
            || scorecard.Dimensions is null
            || scorecard.Findings is null
            || scorecard.Findings.Count
                > AgentAccessEvaluationVersion.MaximumFindings)
        {
            throw Failure("EVALUATION_SCENARIO_SCORECARD_INVALID");
        }
        ValidateDimensions(scorecard.Dimensions);
        ValidateFindings(
            scorecard.Findings,
            scorecard.ApplicationAlias,
            [scorecard.ScenarioId]);
        ValidateAggregate(
            scorecard.Status,
            scorecard.Score,
            scorecard.Coverage,
            scorecard.Confidence,
            scorecard.HasCriticalFinding,
            scorecard.Dimensions,
            validateExactAggregate: true);
    }

    public static void ValidateApplicationScorecard(
        ApplicationScorecard scorecard,
        string reportProfileId)
    {
        ArgumentNullException.ThrowIfNull(scorecard);
        if (!string.Equals(
                scorecard.SchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !string.Equals(
                scorecard.WeightProfileId,
                reportProfileId,
                StringComparison.Ordinal)
            || !IsAlias(scorecard.ApplicationAlias)
            || scorecard.ApplicationFingerprint is not null
                && !IsSha256(scorecard.ApplicationFingerprint)
            || !Enum.IsDefined(scorecard.CollectionStatus)
            || scorecard.ApplicationVersionClass is not null
                && !IsIdentifier(scorecard.ApplicationVersionClass)
            || scorecard.EnvironmentClass is not null
                && !IsIdentifier(scorecard.EnvironmentClass)
            || !AreLimitationsValid(scorecard.Limitations)
            || scorecard.ScenarioIds is null
            || scorecard.ScenarioIds.Count is < 1
                or > AgentAccessEvaluationVersion.MaximumScenarios
            || scorecard.ScenarioIds.Any(value => !IsIdentifier(value))
            || scorecard.ScenarioIds.Distinct(StringComparer.Ordinal).Count()
                != scorecard.ScenarioIds.Count
            || !scorecard.ScenarioIds.SequenceEqual(
                scorecard.ScenarioIds.Order(StringComparer.Ordinal),
                StringComparer.Ordinal)
            || scorecard.Dimensions is null
            || scorecard.Findings is null
            || scorecard.Findings.Count
                > AgentAccessEvaluationVersion.MaximumFindings)
        {
            throw Failure("EVALUATION_APPLICATION_SCORECARD_INVALID");
        }
        ValidateDimensions(scorecard.Dimensions);
        ValidateFindings(
            scorecard.Findings,
            scorecard.ApplicationAlias,
            scorecard.ScenarioIds);
        ValidateAggregate(
            scorecard.Status,
            scorecard.Score,
            scorecard.Coverage,
            scorecard.Confidence,
            scorecard.HasCriticalFinding,
            scorecard.Dimensions,
            validateExactAggregate: true);
    }

    private static void ValidateDimensions(
        IReadOnlyList<DimensionScorecard> dimensions)
    {
        var expected = Enum.GetValues<AccessibilityDimension>();
        if (dimensions.Count != expected.Length
            || !dimensions.Select(value => value.Dimension)
                .SequenceEqual(expected))
        {
            throw Failure("EVALUATION_DIMENSION_SCORECARD_INVALID");
        }

        var totalWeight = 0;
        foreach (var dimension in dimensions)
        {
            if (!Enum.IsDefined(dimension.Dimension)
                || !Enum.IsDefined(dimension.Status)
                || !IsPercent(dimension.Score)
                || !IsPercent(dimension.Coverage)
                || !IsPercent(dimension.Confidence)
                || dimension.Confidence > dimension.Coverage
                || dimension.Weight is < 1 or > 100
                || dimension.EligibleUnits is < 0
                    or > AgentAccessEvaluationVersion.MaximumAggregateEvidenceUnits
                || dimension.PassedUnits is < 0
                || dimension.PassedUnits > dimension.EligibleUnits
                || !IsIdentifier(dimension.EvidenceCode)
                || dimension.Status == EvaluationStatus.Evaluated
                    && (dimension.Score is null
                        || dimension.EligibleUnits == 0)
                || dimension.Status == EvaluationStatus.NotEvaluated
                    && (dimension.Score is not null
                        || dimension.EligibleUnits != 0
                        || dimension.PassedUnits != 0)
                || dimension.Score is int score
                    && score != Percent(
                        dimension.PassedUnits,
                        dimension.EligibleUnits))
            {
                throw Failure("EVALUATION_DIMENSION_SCORECARD_INVALID");
            }
            totalWeight = checked(totalWeight + dimension.Weight);
        }
        if (totalWeight != 100)
        {
            throw Failure("EVALUATION_DIMENSION_SCORECARD_INVALID");
        }
    }

    private static void ValidateFindings(
        IReadOnlyList<EvaluationFinding> findings,
        string applicationAlias,
        IReadOnlyCollection<string> scenarioIds)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        EvaluationFinding? previous = null;
        foreach (var finding in findings)
        {
            ArgumentNullException.ThrowIfNull(finding);
            var expectedId = HashIdentity(
                finding.ApplicationAlias,
                finding.ScenarioId,
                finding.Code,
                finding.Origin,
                finding.Dimension);
            if (!string.Equals(finding.FindingId, expectedId, StringComparison.Ordinal)
                || !Enum.IsDefined(finding.Code)
                || !Enum.IsDefined(finding.Severity)
                || !Enum.IsDefined(finding.Origin)
                || !Enum.IsDefined(finding.Dimension)
                || !string.Equals(
                    finding.ApplicationAlias,
                    applicationAlias,
                    StringComparison.Ordinal)
                || !scenarioIds.Contains(finding.ScenarioId)
                || finding.EvidenceCount is < 0
                    or > AgentAccessEvaluationVersion.MaximumAggregateEvidenceUnits
                || finding.EligibleCount is < 0
                    or > AgentAccessEvaluationVersion.MaximumAggregateEvidenceUnits
                || finding.EvidenceCount > finding.EligibleCount
                || finding.ReleaseBlocking
                    && finding.Severity != EvaluationFindingSeverity.Critical
                || !ids.Add(finding.FindingId)
                || previous is not null
                    && CompareFindings(previous, finding) > 0)
            {
                throw Failure("EVALUATION_FINDING_INVALID");
            }
            previous = finding;
        }
    }

    private static int CompareFindings(
        EvaluationFinding left,
        EvaluationFinding right)
    {
        var severity = right.Severity.CompareTo(left.Severity);
        if (severity != 0) return severity;
        var code = left.Code.CompareTo(right.Code);
        if (code != 0) return code;
        var origin = left.Origin.CompareTo(right.Origin);
        if (origin != 0) return origin;
        var dimension = left.Dimension.CompareTo(right.Dimension);
        if (dimension != 0) return dimension;
        return string.CompareOrdinal(left.FindingId, right.FindingId);
    }

    public static void ValidateRecommendation(AdapterRecommendation value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsSha256(value.RecommendationId)
            || !IsAlias(value.ApplicationAlias)
            || !Enum.IsDefined(value.Kind)
            || value.Priority is < 0 or > 100
            || !IsPercent(value.ExpectedScoreImpact)
            || value.FindingCodes is null
            || value.FindingCodes.Count > 64
            || value.FindingCodes.Any(code => !Enum.IsDefined(code))
            || value.FindingCodes.Distinct().Count() != value.FindingCodes.Count
            || !value.FindingCodes.SequenceEqual(value.FindingCodes.Order())
            || value.Kind == AdapterRecommendationKind.FallbackPerceptionCandidate
                != value.RequiresOwnerDecision)
        {
            throw Failure("EVALUATION_RECOMMENDATION_INVALID");
        }
        var expectedId = HashIdentity(
            value.ApplicationAlias,
            value.Kind,
            string.Join(',', value.FindingCodes));
        if (!string.Equals(value.RecommendationId, expectedId, StringComparison.Ordinal))
        {
            throw Failure("EVALUATION_RECOMMENDATION_INVALID");
        }
    }

    private static void ValidateAggregate(
        EvaluationStatus status,
        int? score,
        int coverage,
        int confidence,
        bool hasCritical,
        IReadOnlyList<DimensionScorecard> dimensions,
        bool validateExactAggregate)
    {
        if (!Enum.IsDefined(status)
            || !IsPercent(score)
            || !IsPercent(coverage)
            || !IsPercent(confidence)
            || confidence > coverage
            || status == EvaluationStatus.Evaluated
                && (score is null || hasCritical)
            || status == EvaluationStatus.NotEvaluated && score is not null
            || hasCritical && status != EvaluationStatus.Blocked)
        {
            throw Failure("EVALUATION_SCORECARD_AGGREGATE_INVALID");
        }
        if (!validateExactAggregate) return;

        var totalWeight = dimensions.Sum(value => value.Weight);
        var expectedCoverage = WeightedPercent(
            dimensions.Select(value => (value.Coverage, value.Weight)),
            totalWeight);
        var expectedConfidence = WeightedPercent(
            dimensions.Select(value => (value.Confidence, value.Weight)),
            totalWeight);
        if (coverage != expectedCoverage || confidence != expectedConfidence)
        {
            throw Failure("EVALUATION_SCORECARD_AGGREGATE_INVALID");
        }
        if (score is not null)
        {
            var evaluated = dimensions.Where(value => value.Score is not null).ToArray();
            var evaluatedWeight = evaluated.Sum(value => value.Weight);
            var expectedScore = WeightedPercent(
                evaluated.Select(value => (value.Score!.Value, value.Weight)),
                evaluatedWeight);
            if (score != expectedScore)
            {
                throw Failure("EVALUATION_SCORECARD_AGGREGATE_INVALID");
            }
        }
    }

    private static int WeightedPercent(
        IEnumerable<(int Value, int Weight)> values,
        int totalWeight) =>
        totalWeight == 0
            ? 0
            : checked((int)Math.Round(
                values.Sum(value => value.Value * value.Weight)
                    / (double)totalWeight,
                MidpointRounding.AwayFromZero));

    private static int Percent(long passed, long eligible) =>
        eligible <= 0
            ? 0
            : Math.Clamp(
                checked((int)Math.Round(
                    Math.Min(passed, eligible) * 100d / eligible,
                    MidpointRounding.AwayFromZero)),
                0,
                100);

    private static int? Difference(int? baseline, int? candidate) =>
        baseline is null || candidate is null
            ? null
            : candidate.Value - baseline.Value;

    private static void ValidateDistinctOrderedEnums(
        IReadOnlyList<EvaluationFindingCode> values)
    {
        if (values.Count > AgentAccessEvaluationVersion.MaximumFindings
            || values.Any(value => !Enum.IsDefined(value))
            || values.Distinct().Count() != values.Count
            || !values.SequenceEqual(values.Order()))
        {
            throw Failure("EVALUATION_COMPARISON_FINDINGS_INVALID");
        }
    }

    private static void ValidateFindingIds(IReadOnlyList<string> values)
    {
        if (values.Count > AgentAccessEvaluationVersion.MaximumFindings
            || values.Any(value => !IsSha256(value))
            || values.Distinct(StringComparer.Ordinal).Count() != values.Count
            || !values.SequenceEqual(values.Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            throw Failure("EVALUATION_COMPARISON_FINDINGS_INVALID");
        }
    }

    private static void EnsureRecommendationOrder(
        IReadOnlyList<AdapterRecommendation> values)
    {
        for (var index = 1; index < values.Count; index++)
        {
            var previous = values[index - 1];
            var current = values[index];
            if (previous.Priority < current.Priority
                || previous.Priority == current.Priority
                    && string.CompareOrdinal(
                        previous.ApplicationAlias,
                        current.ApplicationAlias) > 0)
            {
                throw Failure("EVALUATION_REPORT_ORDER_INVALID");
            }
        }
    }

    private static void EnsureOrdered<T>(
        IReadOnlyList<T> values,
        Func<T, string> key,
        string errorCode)
    {
        for (var index = 1; index < values.Count; index++)
        {
            if (string.CompareOrdinal(
                    key(values[index - 1]),
                    key(values[index])) > 0)
            {
                throw Failure(errorCode);
            }
        }
    }

    private static void ValidateApplicationFingerprints(
        IEnumerable<(string Alias, string? Fingerprint)> values)
    {
        foreach (var group in values.GroupBy(value => value.Alias, StringComparer.Ordinal))
        {
            var fingerprints = group
                .Select(value => value.Fingerprint)
                .Where(value => value is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToArray();
            if (fingerprints.Length > 1)
            {
                throw Failure("EVALUATION_APPLICATION_FINGERPRINT_CONFLICT");
            }
        }
    }

    private static bool AreLimitationsValid(
        IReadOnlyList<EvaluationLimitationCode>? values) =>
        values is not null
        && values.Count <= 32
        && values.All(value => Enum.IsDefined(value))
        && values.Distinct().Count() == values.Count
        && values.SequenceEqual(values.Order());

    private static bool IsEmptySnapshot(SnapshotEvaluationEvidence value) =>
        value == new SnapshotEvaluationEvidence(
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false);

    public static string HashIdentity(params object[] values)
    {
        var identity = string.Join('|', values);
        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            .ToLowerInvariant();
    }

    public static bool IsIdentifier(string? value) =>
        value is { Length: >= 1 }
        && value.Length <= AgentAccessEvaluationVersion.MaximumIdentifierLength
        && IdentifierPattern().IsMatch(value);

    public static bool IsAlias(string? value) =>
        value is { Length: >= 1 }
        && value.Length <= AgentAccessEvaluationVersion.MaximumAliasLength
        && IdentifierPattern().IsMatch(value);

    public static bool IsCommitSha(string? value) =>
        value is { Length: 40 }
        && value.All(char.IsAsciiHexDigit);

    public static bool IsSha256(string? value) =>
        value is { Length: 64 }
        && value.All(char.IsAsciiHexDigit);

    private static void ValidatePrivacy(EvaluationPrivacyPolicy privacy)
    {
        ArgumentNullException.ThrowIfNull(privacy);
        var includesText = privacy.IncludeBoundedNonPasswordNames
            || privacy.IncludeBoundedNonPasswordValues;
        if (includesText
                && privacy.MaximumTextLength is < 1
                    or > AgentAccessEvaluationVersion.MaximumTextEvidenceLength
            || !includesText && privacy.MaximumTextLength != 0)
        {
            throw Failure("EVALUATION_PRIVACY_POLICY_INVALID");
        }
    }

    private static void ValidateScenarioPlan(EvaluationScenarioPlan scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (!IsIdentifier(scenario.ScenarioId)
            || !IsAlias(scenario.ApplicationAlias)
            || scenario.ApplicationFingerprint is not null
                && !IsSha256(scenario.ApplicationFingerprint)
            || !Enum.IsDefined(scenario.MutationPolicy)
            || scenario.RequiredDimensions is null
            || scenario.RequiredDimensions.Count is < 1
                or > 32
            || scenario.RequiredDimensions.Distinct().Count()
                != scenario.RequiredDimensions.Count
            || scenario.RequiredDimensions.Any(value => !Enum.IsDefined(value))
            || scenario.MaximumElements is < 1
                or > AgentAccessEvaluationVersion.MaximumEvidenceUnits
            || scenario.MaximumDurationMs is < 1 or > 86_400_000)
        {
            throw Failure("EVALUATION_SCENARIO_PLAN_INVALID");
        }
    }

    private static void ValidateSnapshot(SnapshotEvaluationEvidence value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var counts = new[]
        {
            value.TotalElements,
            value.EligibleNameElements,
            value.NamedElements,
            value.KnownRoleElements,
            value.StructuredElements,
            value.StableIdentityElements,
            value.DuplicateIdentityElements,
            value.StatefulElements,
            value.StatefulEvidenceElements,
            value.ValueEligibleElements,
            value.ValueEvidenceElements,
            value.InteractiveElements,
            value.InteractiveWithActions,
            value.FocusableElements,
            value.FocusSemanticsElements,
            value.RelationshipEligibleElements,
            value.RelationshipEvidenceElements,
            value.CustomSurfaceElements,
            value.EmptyBoundsElements,
            value.PasswordElements,
            value.PasswordValueExposureCount,
            value.LegacyAccessibilitySignalElements
        };
        if (counts.Any(count => count is < 0
                or > AgentAccessEvaluationVersion.MaximumEvidenceUnits)
            || !Within(value.NamedElements, value.EligibleNameElements)
            || !Within(value.KnownRoleElements, value.TotalElements)
            || !Within(value.StructuredElements, value.TotalElements)
            || !Within(value.StableIdentityElements, value.TotalElements)
            || !Within(value.DuplicateIdentityElements, value.TotalElements)
            || (long)value.StableIdentityElements
                + value.DuplicateIdentityElements > value.TotalElements
            || !Within(value.StatefulEvidenceElements, value.StatefulElements)
            || !Within(value.ValueEvidenceElements, value.ValueEligibleElements)
            || !Within(value.InteractiveWithActions, value.InteractiveElements)
            || !Within(value.FocusSemanticsElements, value.FocusableElements)
            || !Within(
                value.RelationshipEvidenceElements,
                value.RelationshipEligibleElements)
            || !Within(value.CustomSurfaceElements, value.TotalElements)
            || !Within(value.EmptyBoundsElements, value.TotalElements)
            || !Within(value.PasswordElements, value.TotalElements)
            || !Within(
                value.PasswordValueExposureCount,
                value.PasswordElements)
            || !Within(
                value.LegacyAccessibilitySignalElements,
                value.TotalElements))
        {
            throw Failure("EVALUATION_SNAPSHOT_EVIDENCE_INVALID");
        }
    }

    private static void ValidateObservation(ObservationEvaluationEvidence value)
    {
        var counts = new[]
        {
            value.SignalsReceived,
            value.SignalsCoalesced,
            value.SignalsDropped,
            value.CapturesAttempted,
            value.CapturesSucceeded,
            value.CapturesFailed,
            value.CapturesTimedOut,
            value.ExpectedSemanticChanges,
            value.ObservedSemanticChanges,
            value.UnexpectedSemanticChanges,
            value.ProviderGenerationLosses
        };
        if (counts.Any(count => count is < 0
                or > AgentAccessEvaluationVersion.MaximumEvidenceUnits)
            || value.SignalsCoalesced > value.SignalsReceived
            || value.SignalsDropped > value.SignalsReceived
            || value.CapturesSucceeded + value.CapturesFailed
                + value.CapturesTimedOut > value.CapturesAttempted
            || value.ObservedSemanticChanges > value.ExpectedSemanticChanges
            || value.ProviderGenerationLosses > value.CapturesAttempted)
        {
            throw Failure("EVALUATION_OBSERVATION_EVIDENCE_INVALID");
        }
    }

    private static void ValidateAction(ActionEvaluationEvidence value)
    {
        var counts = new[]
        {
            value.ActionsEligible,
            value.ActionsAttempted,
            value.ActionsSucceeded,
            value.ActionsVerified,
            value.ActionsUnknownOutcome,
            value.ActionsUnexpectedlyDenied
        };
        if (counts.Any(count => count is < 0
                or > AgentAccessEvaluationVersion.MaximumEvidenceUnits)
            || value.ActionsAttempted > value.ActionsEligible
            || value.ActionsSucceeded > value.ActionsAttempted
            || value.ActionsVerified > value.ActionsSucceeded
            || value.ActionsUnknownOutcome + value.ActionsUnexpectedlyDenied
                > value.ActionsAttempted)
        {
            throw Failure("EVALUATION_ACTION_EVIDENCE_INVALID");
        }
    }

    private static void ValidateProvider(ProviderEvaluationEvidence value)
    {
        var counts = new[]
        {
            value.RequestsAttempted,
            value.RequestsSucceeded,
            value.Failures,
            value.Timeouts,
            value.Restarts,
            value.GenerationLosses
        };
        if (counts.Any(count => count is < 0
                or > AgentAccessEvaluationVersion.MaximumEvidenceUnits)
            || value.RequestsSucceeded > value.RequestsAttempted
            || value.Failures + value.Timeouts > value.RequestsAttempted
            || value.Restarts > value.RequestsAttempted
            || value.GenerationLosses > value.RequestsAttempted)
        {
            throw Failure("EVALUATION_PROVIDER_EVIDENCE_INVALID");
        }
    }

    private static void ValidateTransport(TransportEvaluationEvidence value)
    {
        var counts = new[]
        {
            value.OperationsCompared,
            value.EquivalentOperations,
            value.CorrelationFailures,
            value.PrivacyFailures
        };
        if (counts.Any(count => count is < 0
                or > AgentAccessEvaluationVersion.MaximumEvidenceUnits)
            || value.EquivalentOperations > value.OperationsCompared
            || value.CorrelationFailures
                > value.OperationsCompared - value.EquivalentOperations
            || value.CorrelationFailures + value.PrivacyFailures
                > value.OperationsCompared)
        {
            throw Failure("EVALUATION_TRANSPORT_EVIDENCE_INVALID");
        }
    }

    private static bool Within(long value, long limit) =>
        value >= 0 && value <= limit;

    private static bool IsPercent(int? value) =>
        value is null or >= 0 and <= 100;

    private static EvaluationContractException Failure(string code) =>
        new(code, "The evaluation document violates its bounded contract.");

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();
}
