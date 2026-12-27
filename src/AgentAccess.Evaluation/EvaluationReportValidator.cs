using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation;

public static class EvaluationReportValidator
{
    public static void Validate(
        EvaluationRunReport report,
        EvaluationWeightProfile profile)
    {
        EvaluationValidators.ValidateRunReport(report);
        EvaluationValidators.ValidateWeightProfile(profile);
        if (!string.Equals(
                report.WeightProfileId,
                profile.ProfileId,
                StringComparison.Ordinal))
        {
            throw Failure("EVALUATION_REPORT_PROFILE_MISMATCH");
        }

        var weights = profile.Dimensions.ToDictionary(
            value => value.Dimension);
        foreach (var scenario in report.Scenarios)
        {
            ValidateDimensionProfile(scenario.Dimensions, weights);
            var critical = scenario.Findings.Any(value =>
                value.Severity == EvaluationFindingSeverity.Critical
                || value.ReleaseBlocking);
            var aggregate = AccessibilityScorer.AggregateDimensions(
                scenario.Dimensions,
                profile.MinimumAggregateCoverage,
                critical);
            var expectedStatus = scenario.CollectionStatus
                == EvaluationCollectionStatus.Blocked
                ? EvaluationStatus.Blocked
                : aggregate.Status;
            if (scenario.Status != expectedStatus
                || scenario.Score != aggregate.Score
                || scenario.Coverage != aggregate.Coverage
                || scenario.Confidence != aggregate.Confidence
                || scenario.HasCriticalFinding != aggregate.HasCritical)
            {
                throw Failure("EVALUATION_REPORT_SCENARIO_AGGREGATE_INVALID");
            }
        }

        var expectedApplications = report.Scenarios
            .GroupBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .Select(group => AccessibilityScorer.AggregateApplication(
                group.Key,
                group.ToArray(),
                profile))
            .OrderBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .ToArray();
        if (!Equivalent(expectedApplications, report.Applications))
        {
            throw Failure("EVALUATION_REPORT_APPLICATION_AGGREGATE_INVALID");
        }

        var runAggregate = AccessibilityScorer.AggregateApplications(
            expectedApplications,
            profile.MinimumAggregateCoverage);
        if (report.Status != runAggregate.Status
            || report.Score != runAggregate.Score
            || report.Coverage != runAggregate.Coverage
            || report.Confidence != runAggregate.Confidence
            || report.HasCriticalFinding != runAggregate.HasCritical)
        {
            throw Failure("EVALUATION_REPORT_AGGREGATE_INVALID");
        }

        foreach (var application in expectedApplications)
        {
            var recommendation = report.Recommendations.Single(value =>
                string.Equals(
                    value.ApplicationAlias,
                    application.ApplicationAlias,
                    StringComparison.Ordinal));
            var expectedCodes = application.Findings
                .Select(value => value.Code)
                .Distinct()
                .Order()
                .ToArray();
            if (!recommendation.FindingCodes.SequenceEqual(expectedCodes))
            {
                throw Failure("EVALUATION_RECOMMENDATION_FINDINGS_INVALID");
            }
        }
    }

    private static void ValidateDimensionProfile(
        IReadOnlyList<DimensionScorecard> dimensions,
        IReadOnlyDictionary<AccessibilityDimension, DimensionWeight> weights)
    {
        foreach (var dimension in dimensions)
        {
            if (!weights.TryGetValue(dimension.Dimension, out var weight)
                || dimension.Weight != weight.Weight
                || dimension.Coverage != EvidenceCoverage(
                    dimension.EligibleUnits,
                    weight.TargetEvidenceUnits))
            {
                throw Failure("EVALUATION_REPORT_DIMENSION_PROFILE_INVALID");
            }
        }
    }

    private static int EvidenceCoverage(long eligibleUnits, int targetUnits) =>
        checked((int)Math.Round(
            Math.Min(eligibleUnits, targetUnits) * 100d / targetUnits,
            MidpointRounding.AwayFromZero));

    private static bool Equivalent<T>(T expected, T actual) =>
        EvaluationJson.Serialize(expected).AsSpan().SequenceEqual(
            EvaluationJson.Serialize(actual));

    private static EvaluationContractException Failure(string code) =>
        new(code, "The evaluation report is inconsistent with its weight profile.");
}
