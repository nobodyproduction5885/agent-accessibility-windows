using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation;

public static class EvaluationComparer
{
    public static EvaluationComparison Compare(
        EvaluationRunReport baseline,
        EvaluationRunReport candidate,
        EvaluationWeightProfile profile)
    {
        EvaluationValidators.ValidateRunReport(baseline);
        EvaluationValidators.ValidateRunReport(candidate);
        EvaluationValidators.ValidateWeightProfile(profile);
        if (!string.Equals(
                baseline.WeightProfileId,
                candidate.WeightProfileId,
                StringComparison.Ordinal)
            || !string.Equals(
                baseline.WeightProfileId,
                profile.ProfileId,
                StringComparison.Ordinal))
        {
            return NotComparable(baseline, candidate, profile.ProfileId);
        }
        EvaluationReportValidator.Validate(baseline, profile);
        EvaluationReportValidator.Validate(candidate, profile);

        var baselineApplications = baseline.Applications.ToDictionary(
            value => value.ApplicationAlias,
            StringComparer.Ordinal);
        var candidateApplications = candidate.Applications.ToDictionary(
            value => value.ApplicationAlias,
            StringComparer.Ordinal);
        var baselineAliases = baselineApplications.Keys
            .Order(StringComparer.Ordinal)
            .ToArray();
        var candidateAliases = candidateApplications.Keys
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (!baselineAliases.SequenceEqual(candidateAliases, StringComparer.Ordinal)
            || baselineAliases.Any(alias => !FingerprintsCompatible(
                baselineApplications[alias],
                candidateApplications[alias]))
            || baselineAliases.Length == 0
            || baseline.Coverage < profile.MinimumComparableCoverage
            || candidate.Coverage < profile.MinimumComparableCoverage)
        {
            return NotComparable(baseline, candidate, profile.ProfileId);
        }
        var common = baselineAliases;

        var dimensionDeltas = Enum.GetValues<AccessibilityDimension>()
            .Select(dimension => CompareDimension(
                dimension,
                common.Select(alias => baselineApplications[alias]).ToArray(),
                common.Select(alias => candidateApplications[alias]).ToArray(),
                profile.RegressionThresholdPoints))
            .ToArray();
        var baselineFindings = common.Select(alias => baselineApplications[alias])
            .SelectMany(value => value.Findings)
            .Select(value => value.Code)
            .ToHashSet();
        var candidateFindings = common.Select(alias => candidateApplications[alias])
            .SelectMany(value => value.Findings)
            .Select(value => value.Code)
            .ToHashSet();
        var newFindings = candidateFindings.Except(baselineFindings)
            .Order()
            .ToArray();
        var resolvedFindings = baselineFindings.Except(candidateFindings)
            .Order()
            .ToArray();
        var baselineFindingIds = common.Select(alias => baselineApplications[alias])
            .SelectMany(value => value.Findings)
            .Select(value => value.FindingId)
            .ToHashSet(StringComparer.Ordinal);
        var candidateFindingIds = common.Select(alias => candidateApplications[alias])
            .SelectMany(value => value.Findings)
            .Select(value => value.FindingId)
            .ToHashSet(StringComparer.Ordinal);
        var newFindingIds = candidateFindingIds.Except(baselineFindingIds)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var resolvedFindingIds = baselineFindingIds.Except(candidateFindingIds)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var scoreDelta = Delta(baseline.Score, candidate.Score);
        var addedCritical = common.Select(alias => candidateApplications[alias])
            .SelectMany(value => value.Findings)
            .Any(value =>
                (value.Severity == EvaluationFindingSeverity.Critical
                    || value.ReleaseBlocking)
                && !baselineFindingIds.Contains(value.FindingId));
        var classification = addedCritical
            || scoreDelta is int negative
                && negative <= -profile.RegressionThresholdPoints
            || dimensionDeltas.Any(value =>
                value.Classification == ScoreComparisonKind.Regression)
            ? ScoreComparisonKind.Regression
            : scoreDelta is int positive
                && positive >= profile.RegressionThresholdPoints
                || dimensionDeltas.Any(value =>
                    value.Classification == ScoreComparisonKind.Improvement)
                ? ScoreComparisonKind.Improvement
                : ScoreComparisonKind.Unchanged;

        var comparison = new EvaluationComparison(
            AgentAccessEvaluationVersion.Schema,
            baseline.RunId,
            candidate.RunId,
            profile.ProfileId,
            classification,
            scoreDelta,
            candidate.Coverage - baseline.Coverage,
            candidate.Confidence - baseline.Confidence,
            dimensionDeltas,
            newFindings,
            resolvedFindings,
            newFindingIds,
            resolvedFindingIds);
        EvaluationValidators.ValidateComparison(comparison);
        return comparison;
    }

    private static DimensionScoreDelta CompareDimension(
        AccessibilityDimension dimension,
        IReadOnlyList<ApplicationScorecard> baseline,
        IReadOnlyList<ApplicationScorecard> candidate,
        int threshold)
    {
        var baselineScore = Average(baseline
            .SelectMany(value => value.Dimensions)
            .Where(value => value.Dimension == dimension && value.Score is not null)
            .Select(value => value.Score!.Value)
            .ToArray());
        var candidateScore = Average(candidate
            .SelectMany(value => value.Dimensions)
            .Where(value => value.Dimension == dimension && value.Score is not null)
            .Select(value => value.Score!.Value)
            .ToArray());
        var scoreDelta = Delta(baselineScore, candidateScore);
        var baselineCoverage = Average(baseline
            .SelectMany(value => value.Dimensions)
            .Where(value => value.Dimension == dimension)
            .Select(value => value.Coverage)
            .ToArray()) ?? 0;
        var candidateCoverage = Average(candidate
            .SelectMany(value => value.Dimensions)
            .Where(value => value.Dimension == dimension)
            .Select(value => value.Coverage)
            .ToArray()) ?? 0;
        var classification = scoreDelta is null
            ? ScoreComparisonKind.NotComparable
            : scoreDelta <= -threshold
                ? ScoreComparisonKind.Regression
                : scoreDelta >= threshold
                    ? ScoreComparisonKind.Improvement
                    : ScoreComparisonKind.Unchanged;
        return new DimensionScoreDelta(
            dimension,
            baselineScore,
            candidateScore,
            scoreDelta,
            candidateCoverage - baselineCoverage,
            classification);
    }

    private static EvaluationComparison NotComparable(
        EvaluationRunReport baseline,
        EvaluationRunReport candidate,
        string profileId) => new(
            AgentAccessEvaluationVersion.Schema,
            baseline.RunId,
            candidate.RunId,
            profileId,
            ScoreComparisonKind.NotComparable,
            null,
            candidate.Coverage - baseline.Coverage,
            candidate.Confidence - baseline.Confidence,
            Enum.GetValues<AccessibilityDimension>()
                .Select(value => new DimensionScoreDelta(
                    value,
                    null,
                    null,
                    null,
                    0,
                    ScoreComparisonKind.NotComparable))
                .ToArray(),
            [],
            [],
            [],
            []);

    private static bool FingerprintsCompatible(
        ApplicationScorecard baseline,
        ApplicationScorecard candidate) =>
        baseline.ApplicationFingerprint is not null
        && candidate.ApplicationFingerprint is not null
        && string.Equals(
            baseline.ApplicationFingerprint,
            candidate.ApplicationFingerprint,
            StringComparison.OrdinalIgnoreCase);

    private static int? Average(IReadOnlyList<int> values) =>
        values.Count == 0
            ? null
            : checked((int)Math.Round(
                values.Average(),
                MidpointRounding.AwayFromZero));

    private static int? Delta(int? baseline, int? candidate) =>
        baseline is null || candidate is null
            ? null
            : candidate.Value - baseline.Value;
}
