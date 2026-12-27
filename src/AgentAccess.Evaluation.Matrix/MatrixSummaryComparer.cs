using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix;

public static class MatrixSummaryComparer
{
    public static MatrixComparison CompareEvidence(
        MatrixPlan baselinePlan, MatrixSufficiencyProfile baselineProfile,
        MatrixAttemptLedger baselineLedger, MatrixRunSummary baselineClaim,
        MatrixPlan candidatePlan, MatrixSufficiencyProfile candidateProfile,
        MatrixAttemptLedger candidateLedger, MatrixRunSummary candidateClaim,
        EvaluationWeightProfile evaluationProfile)
    {
        var baseline = Recompute(baselinePlan, baselineProfile, baselineLedger, baselineClaim, evaluationProfile);
        var candidate = Recompute(candidatePlan, candidateProfile, candidateLedger, candidateClaim, evaluationProfile);
        if (!string.Equals(baseline.SufficiencyProfileHash, candidate.SufficiencyProfileHash, StringComparison.Ordinal))
            throw new MatrixContractException("MATRIX_COMPARISON_PROFILE_MISMATCH", "Matrix comparison profiles differ.");
        return Compare(baseline, candidate, baselineProfile, evaluationProfile);
    }

    private static MatrixRunSummary Recompute(MatrixPlan plan, MatrixSufficiencyProfile profile,
        MatrixAttemptLedger ledger, MatrixRunSummary claim, EvaluationWeightProfile evaluationProfile)
    {
        var attempts = MatrixAttemptIntegrity.ReadAttempts(ledger, plan, profile);
        if (claim.MatrixRunId != ledger.MatrixRunId)
            throw new MatrixContractException("MATRIX_COMPARISON_RUN_MISMATCH", "Matrix comparison run identity differs.");
        MatrixReportValidator.ValidateSummary(claim, plan, profile, evaluationProfile,
            FixedMatrixRecipeCatalog.Create(), attempts);
        return MatrixSufficiencyEvaluator.Summarize(ledger.MatrixRunId, plan, profile,
            evaluationProfile, FixedMatrixRecipeCatalog.Create(), attempts);
    }

    internal static MatrixComparison Compare(
        MatrixRunSummary baseline,
        MatrixRunSummary candidate,
        MatrixSufficiencyProfile sufficiencyProfile,
        EvaluationWeightProfile evaluationProfile)
    {
        MatrixValidators.ValidateRunSummary(baseline, sufficiencyProfile);
        MatrixValidators.ValidateRunSummary(candidate, sufficiencyProfile);
        EvaluationValidators.ValidateWeightProfile(evaluationProfile);
        if (!string.Equals(
                baseline.SufficiencyProfileId,
                candidate.SufficiencyProfileId,
                StringComparison.Ordinal)
            || !string.Equals(baseline.SufficiencyProfileHash, candidate.SufficiencyProfileHash, StringComparison.Ordinal)
            || !string.Equals(baseline.SufficiencyProfileHash, MatrixAttemptIntegrity.HashProfile(sufficiencyProfile), StringComparison.Ordinal)
            || !string.Equals(
                baseline.WeightProfileId,
                candidate.WeightProfileId,
                StringComparison.Ordinal)
            || !string.Equals(
                baseline.WeightProfileId,
                evaluationProfile.ProfileId,
                StringComparison.Ordinal)
            || !string.Equals(
                baseline.EvaluationSchemaVersion,
                candidate.EvaluationSchemaVersion,
                StringComparison.Ordinal)
            || !string.Equals(
                baseline.RecipeCatalogVersion,
                candidate.RecipeCatalogVersion,
                StringComparison.Ordinal))
        {
            return NotComparable(
                baseline,
                candidate,
                sufficiencyProfile.ProfileId);
        }

        var baselineByAlias = baseline.Applications.ToDictionary(
            value => value.ApplicationAlias,
            StringComparer.Ordinal);
        var candidateByAlias = candidate.Applications.ToDictionary(
            value => value.ApplicationAlias,
            StringComparer.Ordinal);
        var aliases = baselineByAlias.Keys.Order(StringComparer.Ordinal).ToArray();
        if (!aliases.SequenceEqual(
                candidateByAlias.Keys.Order(StringComparer.Ordinal),
                StringComparer.Ordinal))
        {
            return NotComparable(
                baseline,
                candidate,
                sufficiencyProfile.ProfileId);
        }

        var applications = aliases.Select(alias => CompareApplication(
                baselineByAlias[alias],
                candidateByAlias[alias],
                evaluationProfile.RegressionThresholdPoints))
            .ToArray();
        var classification = applications.Any(value =>
                value.Classification == ScoreComparisonKind.NotComparable)
            ? ScoreComparisonKind.NotComparable
            : applications.Any(value =>
                value.Classification == ScoreComparisonKind.Regression)
                ? ScoreComparisonKind.Regression
                : applications.Any(value =>
                    value.Classification == ScoreComparisonKind.Improvement)
                    ? ScoreComparisonKind.Improvement
                    : ScoreComparisonKind.Unchanged;
        var result = new MatrixComparison(
            AgentAccessMatrixVersion.Schema,
            baseline.MatrixRunId,
            candidate.MatrixRunId,
            sufficiencyProfile.ProfileId,
            baseline.AttemptSetHash,
            candidate.AttemptSetHash,
            classification,
            applications);
        MatrixValidators.ValidateComparison(result);
        return result;
    }

    private static MatrixApplicationComparison CompareApplication(
        MatrixApplicationSummary baseline,
        MatrixApplicationSummary candidate,
        int threshold)
    {
        var comparable = baseline.Sufficiency == MatrixEvidenceSufficiency.Sufficient
            && candidate.Sufficiency == MatrixEvidenceSufficiency.Sufficient
            && baseline.StableApplicationFingerprint is not null
            && candidate.StableApplicationFingerprint is not null
            && string.Equals(
                baseline.StableApplicationFingerprint,
                candidate.StableApplicationFingerprint,
                StringComparison.OrdinalIgnoreCase)
            && baseline.Score.Median is not null
            && candidate.Score.Median is not null;
        if (!comparable)
        {
            return new MatrixApplicationComparison(
                baseline.ApplicationAlias,
                ScoreComparisonKind.NotComparable,
                null,
                candidate.Coverage.Median.GetValueOrDefault()
                    - baseline.Coverage.Median.GetValueOrDefault(),
                candidate.Confidence.Minimum.GetValueOrDefault()
                    - baseline.Confidence.Minimum.GetValueOrDefault(),
                [],
                [],
                CompareDimensions(baseline, candidate, threshold),
                [],
                []);
        }

        var baselineIdentities = PersistentIdentities(baseline);
        var candidateIdentities = PersistentIdentities(candidate);
        var addedIdentities = candidateIdentities.Except(baselineIdentities).ToArray();
        var resolvedIdentities = baselineIdentities.Except(candidateIdentities).ToArray();
        var added = addedIdentities.Select(value => value.Code).Distinct().Order().ToArray();
        var resolved = resolvedIdentities.Select(value => value.Code).Distinct().Order().ToArray();
        var dimensions = CompareDimensions(baseline, candidate, threshold);
        var scoreDelta = candidate.Score.Median!.Value
            - baseline.Score.Median!.Value;
        var significantFinding = addedIdentities.Any(value =>
            value.MaximumSeverity == EvaluationFindingSeverity.Critical
            || value.Origin == EvaluationFindingOrigin.AgentAccess
                && value.MaximumSeverity >= EvaluationFindingSeverity.Error);
        var classification = significantFinding || scoreDelta <= -threshold
                || dimensions.Any(value => value.Classification == ScoreComparisonKind.Regression)
            ? ScoreComparisonKind.Regression
            : scoreDelta >= threshold || dimensions.Any(value => value.Classification == ScoreComparisonKind.Improvement)
                ? ScoreComparisonKind.Improvement
                : ScoreComparisonKind.Unchanged;
        return new MatrixApplicationComparison(
            baseline.ApplicationAlias,
            classification,
            scoreDelta,
            candidate.Coverage.Median.GetValueOrDefault()
                - baseline.Coverage.Median.GetValueOrDefault(),
            candidate.Confidence.Minimum.GetValueOrDefault()
                - baseline.Confidence.Minimum.GetValueOrDefault(),
            added,
            resolved,
            dimensions,
            addedIdentities,
            resolvedIdentities);
    }

    private static MatrixFindingIdentity[] PersistentIdentities(MatrixApplicationSummary summary) => summary.Findings
        .Where(value => value.Persistent)
        .Select(value => new MatrixFindingIdentity(value.Code, value.Origin, value.MaximumSeverity))
        .OrderBy(value => value.Code).ThenBy(value => value.Origin).ThenBy(value => value.MaximumSeverity).ToArray();

    private static MatrixDimensionComparison[] CompareDimensions(
        MatrixApplicationSummary baseline, MatrixApplicationSummary candidate, int threshold) =>
        Enum.GetValues<AccessibilityDimension>().Order().Select(dimension =>
        {
            var left = baseline.Dimensions.Single(value => value.Dimension == dimension);
            var right = candidate.Dimensions.Single(value => value.Dimension == dimension);
            var score = right.Score.Median - left.Score.Median;
            var coverage = right.Coverage.Median - left.Coverage.Median;
            var confidence = right.Confidence.Minimum - left.Confidence.Minimum;
            var range = right.Score.Range - left.Score.Range;
            var classification = score is null || coverage is null || confidence is null || range is null
                ? ScoreComparisonKind.NotComparable
                : score <= -threshold || coverage <= -threshold || confidence <= -threshold || range >= threshold
                    ? ScoreComparisonKind.Regression
                    : score >= threshold || coverage >= threshold || confidence >= threshold || range <= -threshold
                        ? ScoreComparisonKind.Improvement
                        : ScoreComparisonKind.Unchanged;
            return new MatrixDimensionComparison(dimension, left.Score.Median, right.Score.Median,
                score, range, coverage, confidence, classification);
        }).ToArray();

    private static MatrixComparison NotComparable(
        MatrixRunSummary baseline,
        MatrixRunSummary candidate,
        string profileId)
    {
        var aliases = baseline.Applications.Select(value => value.ApplicationAlias)
            .Union(
                candidate.Applications.Select(value => value.ApplicationAlias),
                StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var result = new MatrixComparison(
            AgentAccessMatrixVersion.Schema,
            baseline.MatrixRunId,
            candidate.MatrixRunId,
            profileId,
            baseline.AttemptSetHash,
            candidate.AttemptSetHash,
            ScoreComparisonKind.NotComparable,
            aliases.Select(alias => new MatrixApplicationComparison(
                    alias,
                    ScoreComparisonKind.NotComparable,
                    null,
                    0,
                    0,
                    [],
                    [],
                    [],
                    [],
                    []))
                .ToArray());
        MatrixValidators.ValidateComparison(result);
        return result;
    }
}
