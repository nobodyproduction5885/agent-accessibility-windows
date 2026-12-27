using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation;

public static class DefaultEvaluationWeights
{
    public static EvaluationWeightProfile Create() => new(
        AgentAccessEvaluationVersion.WeightProfile,
        "agentaccess-semantic-score-1",
        [
            new(AccessibilityDimension.Discoverability, 14, 50),
            new(AccessibilityDimension.Structure, 10, 50),
            new(AccessibilityDimension.Identity, 10, 50),
            new(AccessibilityDimension.StateValue, 10, 30),
            new(AccessibilityDimension.Actionability, 14, 20),
            new(AccessibilityDimension.FocusNavigation, 8, 20),
            new(AccessibilityDimension.Relationships, 6, 20),
            new(AccessibilityDimension.Observation, 12, 20),
            new(AccessibilityDimension.ProviderStability, 8, 20),
            new(AccessibilityDimension.PrivacySafety, 6, 1),
            new(AccessibilityDimension.TransportEquivalence, 2, 10)
        ],
        MinimumAggregateCoverage: 60,
        MinimumComparableCoverage: 60,
        RegressionThresholdPoints: 5,
        MaximumFindings: 1_000);
}

public static class AccessibilityScorer
{
    public static ScenarioScorecard ScoreScenario(
        ScenarioEvaluationEvidence evidence,
        EvaluationWeightProfile profile)
    {
        EvaluationValidators.ValidateScenarioEvidence(evidence);
        EvaluationValidators.ValidateWeightProfile(profile);
        var findings = EvaluationFindingEngine.Evaluate(evidence, profile);
        var dimensions = profile.Dimensions
            .OrderBy(value => value.Dimension)
            .Select(weight => ScoreDimension(evidence, weight))
            .ToArray();
        return CreateScenarioScorecard(evidence, profile, dimensions, findings);
    }

    public static EvaluationRunReport ScoreRun(
        EvaluationRunEvidence run,
        EvaluationWeightProfile profile)
    {
        EvaluationValidators.ValidateRunEvidence(run);
        EvaluationValidators.ValidateWeightProfile(profile);
        if (!string.Equals(
                run.WeightProfileId,
                profile.ProfileId,
                StringComparison.Ordinal))
        {
            throw new EvaluationContractException(
                "EVALUATION_WEIGHT_PROFILE_MISMATCH",
                "The run and weight profile identities differ.");
        }

        var scenarioScorecards = run.Scenarios
            .Select(value => ScoreScenario(value, profile))
            .OrderBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .ThenBy(value => value.ScenarioId, StringComparer.Ordinal)
            .ToArray();
        var applications = scenarioScorecards
            .GroupBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .Select(group => AggregateApplication(group.Key, group.ToArray(), profile))
            .OrderBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .ToArray();
        var recommendations = applications
            .Select(value => AdapterRecommendationEngine.Recommend(value, run.Scenarios))
            .OrderByDescending(value => value.Priority)
            .ThenBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .ToArray();
        var aggregate = AggregateApplications(
            applications,
            profile.MinimumAggregateCoverage);

        var report = new EvaluationRunReport(
            AgentAccessEvaluationVersion.Schema,
            run.RunId,
            run.PlanId,
            run.WeightProfileId,
            run.SourceCommitSha,
            run.SourcePackageId,
            run.CompletedAtUtc,
            aggregate.Status,
            aggregate.Score,
            aggregate.Coverage,
            aggregate.Confidence,
            aggregate.HasCritical,
            scenarioScorecards,
            applications,
            recommendations);
        EvaluationValidators.ValidateRunReport(report);
        return report;
    }

    private static ScenarioScorecard CreateScenarioScorecard(
        ScenarioEvaluationEvidence evidence,
        EvaluationWeightProfile profile,
        IReadOnlyList<DimensionScorecard> dimensions,
        IReadOnlyList<EvaluationFinding> findings)
    {
        var critical = findings.Any(value =>
            value.Severity == EvaluationFindingSeverity.Critical
            || value.ReleaseBlocking);
        var aggregate = AggregateDimensions(
            dimensions,
            profile.MinimumAggregateCoverage,
            critical);
        var status = evidence.CollectionStatus == EvaluationCollectionStatus.Blocked
            ? EvaluationStatus.Blocked
            : aggregate.Status;
        return new ScenarioScorecard(
            AgentAccessEvaluationVersion.Schema,
            profile.ProfileId,
            evidence.ScenarioId,
            evidence.ApplicationAlias,
            evidence.ApplicationFingerprint,
            evidence.CollectionStatus,
            evidence.ApplicationVersionClass,
            evidence.EnvironmentClass,
            evidence.Limitations.Order().ToArray(),
            status,
            aggregate.Score,
            aggregate.Coverage,
            aggregate.Confidence,
            aggregate.HasCritical,
            dimensions,
            findings);
    }

    internal static ApplicationScorecard AggregateApplication(
        string applicationAlias,
        IReadOnlyList<ScenarioScorecard> scenarios,
        EvaluationWeightProfile profile)
    {
        var dimensions = profile.Dimensions
            .OrderBy(value => value.Dimension)
            .Select(weight => AggregateDimension(
                weight,
                scenarios.SelectMany(value => value.Dimensions)
                    .Where(value => value.Dimension == weight.Dimension)
                    .ToArray()))
            .ToArray();
        var findings = scenarios
            .SelectMany(value => value.Findings)
            .GroupBy(value => value.FindingId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderByDescending(value => value.Severity)
            .ThenBy(value => value.Code)
            .ThenBy(value => value.Origin)
            .ThenBy(value => value.Dimension)
            .ThenBy(value => value.FindingId, StringComparer.Ordinal)
            .Take(profile.MaximumFindings)
            .ToArray();
        var critical = findings.Any(value =>
            value.Severity == EvaluationFindingSeverity.Critical
            || value.ReleaseBlocking);
        var aggregate = AggregateDimensions(
            dimensions,
            profile.MinimumAggregateCoverage,
            critical);
        var blocked = scenarios.Any(value =>
            value.CollectionStatus == EvaluationCollectionStatus.Blocked);
        var fingerprints = scenarios
            .Select(value => value.ApplicationFingerprint)
            .Where(value => value is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var fingerprint = fingerprints.Length == 1 ? fingerprints[0] : null;
        var collectionStatus = blocked
            ? EvaluationCollectionStatus.Blocked
            : scenarios.Any(value =>
                value.CollectionStatus == EvaluationCollectionStatus.Evaluated)
                ? EvaluationCollectionStatus.Evaluated
                : EvaluationCollectionStatus.NotEvaluated;
        var versionClass = SingleOptional(
            scenarios.Select(value => value.ApplicationVersionClass));
        var environmentClass = SingleOptional(
            scenarios.Select(value => value.EnvironmentClass));
        return new ApplicationScorecard(
            AgentAccessEvaluationVersion.Schema,
            profile.ProfileId,
            applicationAlias,
            fingerprint,
            collectionStatus,
            versionClass,
            environmentClass,
            scenarios.SelectMany(value => value.Limitations)
                .Distinct()
                .Order()
                .ToArray(),
            blocked ? EvaluationStatus.Blocked : aggregate.Status,
            aggregate.Score,
            aggregate.Coverage,
            aggregate.Confidence,
            aggregate.HasCritical,
            scenarios.Select(value => value.ScenarioId)
                .Order(StringComparer.Ordinal)
                .ToArray(),
            dimensions,
            findings);
    }

    private static DimensionScorecard ScoreDimension(
        ScenarioEvaluationEvidence evidence,
        DimensionWeight weight)
    {
        if (!evidence.RequiredDimensions.Contains(weight.Dimension))
        {
            return CreateDimensionScorecard(
                weight,
                Metric.None("EVALUATION_DIMENSION_NOT_REQUIRED"));
        }
        if (evidence.CollectionStatus != EvaluationCollectionStatus.Evaluated
            && weight.Dimension != AccessibilityDimension.ProviderStability)
        {
            return CreateDimensionScorecard(
                weight,
                Metric.None("EVALUATION_DIMENSION_NOT_COLLECTED"));
        }
        var snapshotQuality = evidence.Snapshot.Truncated ? 70 : 100;
        var metric = weight.Dimension switch
        {
            AccessibilityDimension.Discoverability => new Metric(
                evidence.Snapshot.NamedElements,
                evidence.Snapshot.EligibleNameElements,
                snapshotQuality,
                "EVALUATION_NAMES"),
            AccessibilityDimension.Structure => new Metric(
                evidence.Snapshot.KnownRoleElements
                    + evidence.Snapshot.StructuredElements,
                checked(evidence.Snapshot.TotalElements * 2L),
                snapshotQuality,
                "EVALUATION_STRUCTURE"),
            AccessibilityDimension.Identity => new Metric(
                evidence.Snapshot.StableIdentityElements,
                evidence.Snapshot.TotalElements,
                snapshotQuality,
                "EVALUATION_IDENTITY"),
            AccessibilityDimension.StateValue => new Metric(
                evidence.Snapshot.StatefulEvidenceElements
                    + evidence.Snapshot.ValueEvidenceElements,
                evidence.Snapshot.StatefulElements
                    + evidence.Snapshot.ValueEligibleElements,
                snapshotQuality,
                "EVALUATION_STATE_VALUE"),
            AccessibilityDimension.Actionability => ActionMetric(evidence, snapshotQuality),
            AccessibilityDimension.FocusNavigation => new Metric(
                evidence.Snapshot.FocusSemanticsElements,
                evidence.Snapshot.FocusableElements,
                snapshotQuality,
                "EVALUATION_FOCUS"),
            AccessibilityDimension.Relationships => new Metric(
                evidence.Snapshot.RelationshipEvidenceElements,
                evidence.Snapshot.RelationshipEligibleElements,
                snapshotQuality,
                "EVALUATION_RELATIONSHIPS"),
            AccessibilityDimension.Observation => ObservationMetric(evidence),
            AccessibilityDimension.ProviderStability => ProviderMetric(evidence),
            AccessibilityDimension.PrivacySafety => PrivacyMetric(evidence),
            AccessibilityDimension.TransportEquivalence => TransportMetric(evidence),
            _ => throw new ArgumentOutOfRangeException(nameof(weight))
        };
        return CreateDimensionScorecard(weight, metric);
    }

    private static Metric ActionMetric(
        ScenarioEvaluationEvidence evidence,
        int quality)
    {
        long passed = evidence.Snapshot.InteractiveWithActions;
        long eligible = evidence.Snapshot.InteractiveElements;
        if (evidence.Action is { } action)
        {
            passed += action.ActionsVerified;
            eligible += action.ActionsAttempted;
            if (action.ActionsUnknownOutcome > 0)
            {
                quality = Math.Min(quality, 60);
            }
        }
        return new Metric(passed, eligible, quality, "EVALUATION_ACTIONS");
    }

    private static Metric ObservationMetric(ScenarioEvaluationEvidence evidence)
    {
        if (evidence.Observation is not { } value)
        {
            return Metric.None("EVALUATION_OBSERVATION_NOT_EVALUATED");
        }
        var retainedSignals = Math.Max(0, value.SignalsReceived - value.SignalsDropped);
        var passed = retainedSignals
            + value.CapturesSucceeded
            + value.ObservedSemanticChanges;
        var eligible = value.SignalsReceived
            + value.CapturesAttempted
            + value.ExpectedSemanticChanges;
        var failures = value.CapturesFailed
            + value.CapturesTimedOut
            + value.ProviderGenerationLosses
            + value.UnexpectedSemanticChanges;
        var quality = failures == 0
            ? 100
            : Math.Max(0, 100 - checked((int)Math.Min(100, failures * 10)));
        return new Metric(passed, eligible, quality, "EVALUATION_OBSERVATION");
    }

    private static Metric ProviderMetric(ScenarioEvaluationEvidence evidence)
    {
        if (evidence.Provider is not { } value)
        {
            return Metric.None("EVALUATION_PROVIDER_NOT_EVALUATED");
        }
        var passed = value.RequestsSucceeded + (value.FinalHealthy ? 1 : 0);
        var eligible = value.RequestsAttempted + 1L;
        var penalty = value.Failures + value.Timeouts
            + value.GenerationLosses + value.Restarts;
        var quality = Math.Max(0, 100 - checked((int)Math.Min(100, penalty * 10L)));
        return new Metric(passed, eligible, quality, "EVALUATION_PROVIDER");
    }

    private static Metric PrivacyMetric(ScenarioEvaluationEvidence evidence)
    {
        var failures = evidence.Snapshot.PasswordValueExposureCount
            + (evidence.Transport?.PrivacyFailures ?? 0);
        return new Metric(
            failures == 0 ? 1 : 0,
            1,
            failures == 0 ? 100 : 0,
            "EVALUATION_PRIVACY");
    }

    private static Metric TransportMetric(ScenarioEvaluationEvidence evidence)
    {
        if (evidence.Transport is not { } value)
        {
            return Metric.None("EVALUATION_TRANSPORT_NOT_EVALUATED");
        }
        return new Metric(
            value.EquivalentOperations,
            value.OperationsCompared,
            value.PrivacyFailures == 0 ? 100 : 0,
            "EVALUATION_TRANSPORT");
    }

    private static DimensionScorecard CreateDimensionScorecard(
        DimensionWeight weight,
        Metric metric)
    {
        if (metric.Eligible <= 0)
        {
            return new DimensionScorecard(
                weight.Dimension,
                EvaluationStatus.NotEvaluated,
                null,
                0,
                0,
                weight.Weight,
                0,
                0,
                metric.Code);
        }
        var score = Percent(metric.Passed, metric.Eligible);
        var coverage = Percent(
            Math.Min(metric.Eligible, weight.TargetEvidenceUnits),
            weight.TargetEvidenceUnits);
        var confidence = Math.Min(coverage, Math.Clamp(metric.Quality, 0, 100));
        return new DimensionScorecard(
            weight.Dimension,
            EvaluationStatus.Evaluated,
            score,
            coverage,
            confidence,
            weight.Weight,
            metric.Eligible,
            Math.Min(metric.Passed, metric.Eligible),
            metric.Code);
    }

    private static DimensionScorecard AggregateDimension(
        DimensionWeight weight,
        IReadOnlyList<DimensionScorecard> dimensions)
    {
        var evaluated = dimensions
            .Where(value => value.Status != EvaluationStatus.NotEvaluated
                && value.Score is not null)
            .ToArray();
        var coverage = Average(dimensions.Select(value => value.Coverage));
        var confidence = Average(dimensions.Select(value => value.Confidence));
        if (evaluated.Length == 0)
        {
            return new DimensionScorecard(
                weight.Dimension,
                EvaluationStatus.NotEvaluated,
                null,
                coverage,
                confidence,
                weight.Weight,
                0,
                0,
                "EVALUATION_DIMENSION_NOT_EVALUATED");
        }
        var eligible = evaluated.Sum(value => value.EligibleUnits);
        var passed = evaluated.Sum(value => value.PassedUnits);
        return new DimensionScorecard(
            weight.Dimension,
            EvaluationStatus.Evaluated,
            Percent(passed, eligible),
            coverage,
            confidence,
            weight.Weight,
            eligible,
            passed,
            "EVALUATION_DIMENSION_AGGREGATE");
    }

    internal static AggregateResult AggregateDimensions(
        IReadOnlyList<DimensionScorecard> dimensions,
        int minimumCoverage,
        bool critical)
    {
        var evaluated = dimensions
            .Where(value => value.Score is not null)
            .ToArray();
        var totalWeight = dimensions.Sum(value => value.Weight);
        var coverage = totalWeight == 0
            ? 0
            : Round(dimensions.Sum(value => value.Coverage * value.Weight)
                / (double)totalWeight);
        var confidence = totalWeight == 0
            ? 0
            : Round(dimensions.Sum(value => value.Confidence * value.Weight)
                / (double)totalWeight);
        if (evaluated.Length == 0)
        {
            return new AggregateResult(
                critical ? EvaluationStatus.Blocked : EvaluationStatus.NotEvaluated,
                null,
                coverage,
                confidence,
                critical);
        }
        var evaluatedWeight = evaluated.Sum(value => value.Weight);
        int? score = coverage >= minimumCoverage
            ? Round(evaluated.Sum(value => value.Score!.Value * value.Weight)
                / (double)evaluatedWeight)
            : null;
        return new AggregateResult(
            critical
                ? EvaluationStatus.Blocked
                : score is null
                    ? EvaluationStatus.NotEvaluated
                    : EvaluationStatus.Evaluated,
            score,
            coverage,
            confidence,
            critical);
    }

    internal static AggregateResult AggregateApplications(
        IReadOnlyList<ApplicationScorecard> values,
        int minimumCoverage)
    {
        var evaluated = values.Where(value => value.Score is not null).ToArray();
        var critical = values.Any(value => value.HasCriticalFinding);
        var blocked = values.Any(value => value.Status == EvaluationStatus.Blocked);
        var coverage = Average(values.Select(value => value.Coverage));
        var confidence = Average(values.Select(value => value.Confidence));
        int? score = evaluated.Length > 0 && coverage >= minimumCoverage
            ? Average(evaluated.Select(value => value.Score!.Value))
            : null;
        return new AggregateResult(
            critical || blocked
                ? EvaluationStatus.Blocked
                : score is null
                    ? EvaluationStatus.NotEvaluated
                    : EvaluationStatus.Evaluated,
            score,
            coverage,
            confidence,
            critical);
    }

    private static int Average(IEnumerable<int> values)
    {
        var array = values.ToArray();
        return array.Length == 0 ? 0 : Round(array.Average());
    }

    private static string? SingleOptional(IEnumerable<string?> values)
    {
        var distinct = values
            .Where(value => value is not null)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        return distinct.Length == 1 ? distinct[0] : null;
    }

    private static int Percent(long passed, long eligible) =>
        eligible <= 0
            ? 0
            : Math.Clamp(Round(Math.Min(passed, eligible) * 100d / eligible), 0, 100);

    private static int Round(double value) => checked((int)Math.Round(
        value,
        MidpointRounding.AwayFromZero));

    private sealed record Metric(
        long Passed,
        long Eligible,
        int Quality,
        string Code)
    {
        public static Metric None(string code) => new(0, 0, 0, code);
    }

    internal sealed record AggregateResult(
        EvaluationStatus Status,
        int? Score,
        int Coverage,
        int Confidence,
        bool HasCritical);
}
