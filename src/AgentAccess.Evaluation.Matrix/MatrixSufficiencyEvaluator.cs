using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix;

public static class MatrixSufficiencyEvaluator
{
    public static MatrixRunSummary Summarize(
        string matrixRunId,
        MatrixPlan plan,
        MatrixSufficiencyProfile profile,
        EvaluationWeightProfile evaluationProfile,
        IReadOnlyList<MatrixApplicationRecipe> recipes,
        IReadOnlyList<MatrixAttemptRecord> attempts)
    {
        if (!EvaluationValidators.IsIdentifier(matrixRunId))
        {
            throw Failure("MATRIX_RUN_ID_INVALID");
        }
        MatrixValidators.ValidatePlan(plan, recipes);
        MatrixValidators.ValidateSufficiencyProfile(profile);
        EvaluationValidators.ValidateWeightProfile(evaluationProfile);
        if (!string.Equals(
                plan.WeightProfileId,
                evaluationProfile.ProfileId,
                StringComparison.Ordinal))
        {
            throw Failure("MATRIX_EVALUATION_PROFILE_MISMATCH");
        }
        ArgumentNullException.ThrowIfNull(attempts);

        var attemptIds = new HashSet<string>(StringComparer.Ordinal);
        var applications = plan.Applications.ToDictionary(
            value => value.ApplicationAlias,
            StringComparer.Ordinal);
        var recipesById = recipes.ToDictionary(
            value => value.RecipeId,
            StringComparer.Ordinal);
        foreach (var attempt in attempts)
        {
            MatrixValidators.ValidateAttempt(attempt);
            if (!string.Equals(
                    attempt.MatrixRunId,
                    matrixRunId,
                    StringComparison.Ordinal)
                || attempt.Status == MatrixAttemptStatus.NotRun
                || !attemptIds.Add(attempt.AttemptId)
                || !applications.TryGetValue(
                    attempt.ApplicationAlias,
                    out var application)
                || !string.Equals(
                    attempt.RecipeId,
                    application.RecipeId,
                    StringComparison.Ordinal)
                || !recipesById.TryGetValue(attempt.RecipeId, out var recipe)
                || attempt.AttachedToExisting && !recipe.AllowAttachToExisting
                || recipe.OwnershipPolicy
                        == MatrixOwnershipPolicy.NeverOwnExisting
                    && attempt.OwnedTarget
                || attempt.Status == MatrixAttemptStatus.Evaluated
                    && recipe.OwnershipPolicy
                        == MatrixOwnershipPolicy.OwnLaunchedProcessOnly
                    && !attempt.OwnedTarget)
            {
                throw Failure("MATRIX_ATTEMPT_SCOPE_INVALID");
            }
            if (attempt.Status == MatrixAttemptStatus.Evaluated)
            {
                ValidateEvaluation(
                    attempt.Application!,
                    attempt.Recommendation!,
                    evaluationProfile);
            }
        }

        var summaries = plan.Applications
            .Select(application => SummarizeApplication(
                application,
                profile,
                attempts.Where(value => string.Equals(
                        value.ApplicationAlias,
                        application.ApplicationAlias,
                        StringComparison.Ordinal))
                    .OrderBy(value => value.Warmup ? 0 : 1)
                    .ThenBy(value => value.AttemptNumber)
                    .ThenBy(value => value.AttemptId, StringComparer.Ordinal)
                    .ToArray()))
            .OrderBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .ToArray();

        var started = attempts.Count == 0
            ? plan.CreatedAtUtc
            : attempts.Min(value => value.StartedAtUtc);
        var completed = attempts.Count == 0
            ? plan.CreatedAtUtc
            : attempts.Max(value => value.CompletedAtUtc);
        var result = new MatrixRunSummary(
            AgentAccessMatrixVersion.Schema,
            matrixRunId,
            plan.PlanId,
            plan.SourceCommitSha,
            plan.SourcePackageId,
            plan.EvaluationSchemaVersion,
            plan.WeightProfileId,
            plan.RecipeCatalogVersion,
            profile.ProfileId,
            MatrixAttemptIntegrity.HashPlan(plan),
            MatrixAttemptIntegrity.HashProfile(profile),
            MatrixAttemptIntegrity.ComputeSetHash(attempts),
            started,
            completed,
            summaries);
        MatrixValidators.ValidateRunSummary(result, profile);
        return result;
    }

    private static MatrixApplicationSummary SummarizeApplication(
        MatrixApplicationPlan plan,
        MatrixSufficiencyProfile profile,
        IReadOnlyList<MatrixAttemptRecord> attempts)
    {
        if (attempts.Any(value =>
                !string.Equals(value.RecipeId, plan.RecipeId, StringComparison.Ordinal))
            || attempts.Count(value => value.Warmup) > plan.WarmupAttempts
            || attempts.Count(value => !value.Warmup) > plan.MaximumAttempts
            || attempts.GroupBy(value => (value.Warmup, value.AttemptNumber))
                .Any(group => group.Count() != 1)
            || !HasContiguousNumbers(attempts.Where(value => value.Warmup))
            || !HasContiguousNumbers(attempts.Where(value => !value.Warmup)))
        {
            throw Failure("MATRIX_ATTEMPT_SCOPE_INVALID");
        }

        var measured = attempts.Where(value => !value.Warmup).ToArray();
        MatrixRetryPolicy.ValidateHistory(plan, measured);
        var evaluated = measured.Where(value =>
            value.Status == MatrixAttemptStatus.Evaluated).ToArray();
        var fingerprints = evaluated
            .Select(value => value.Application!.ApplicationFingerprint)
            .Where(value => value is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var fingerprintStable = evaluated.Length > 0
            && evaluated.All(value =>
                value.Application!.ApplicationFingerprint is not null)
            && fingerprints.Length == 1;
        var stableFingerprint = fingerprintStable ? fingerprints[0] : null;

        var score = Distribution(evaluated
            .Select(value => value.Application!.Score)
            .Where(value => value is not null)
            .Select(value => value!.Value));
        var coverage = Distribution(evaluated.Select(value =>
            value.Application!.Coverage));
        var confidence = Distribution(evaluated.Select(value =>
            value.Application!.Confidence));
        var dimensions = Enum.GetValues<AccessibilityDimension>()
            .Select(dimension => new MatrixDimensionDistribution(
                dimension,
                Distribution(evaluated.Select(value =>
                        value.Application!.Dimensions.Single(item =>
                            item.Dimension == dimension).Score)
                    .Where(value => value is not null)
                    .Select(value => value!.Value)),
                Distribution(evaluated.Select(value =>
                    value.Application!.Dimensions.Single(item =>
                        item.Dimension == dimension).Coverage)),
                Distribution(evaluated.Select(value =>
                    value.Application!.Dimensions.Single(item =>
                        item.Dimension == dimension).Confidence))))
            .ToArray();

        var findings = evaluated
            .SelectMany(attempt => attempt.Application!.Findings.Select(finding =>
                (attempt.AttemptId, Finding: finding)))
            .GroupBy(value => (value.Finding.Code, value.Finding.Origin))
            .Select(group =>
            {
                var attemptCount = group
                    .Select(value => value.AttemptId)
                    .Distinct(StringComparer.Ordinal)
                    .Count();
                return new MatrixFindingFrequency(
                    group.Key.Code,
                    group.Key.Origin,
                    group.Max(value => value.Finding.Severity),
                    attemptCount,
                    evaluated.Length,
                    Persistent: evaluated.Length > 0
                        && attemptCount == evaluated.Length,
                    Intermittent: attemptCount > 0
                        && attemptCount < evaluated.Length);
            })
            .OrderByDescending(value => value.MaximumSeverity)
            .ThenBy(value => value.Code)
            .ThenBy(value => value.Origin)
            .ToArray();
        var failures = attempts
            .SelectMany(value => value.Failures)
            .Distinct()
            .Order()
            .ToArray();
        var cleanupFailures = attempts.Count(value => !value.CleanupSucceeded);
        var recommendations = evaluated
            .Select(value => value.Recommendation!.Kind)
            .Distinct()
            .ToArray();

        var sufficiency = DetermineSufficiency(
            measured,
            evaluated,
            profile,
            fingerprintStable,
            score,
            coverage,
            confidence,
            dimensions,
            findings,
            cleanupFailures,
            recommendations);
        var decision = Decide(
            sufficiency,
            findings,
            recommendations,
            evaluated);
        return new MatrixApplicationSummary(
            AgentAccessMatrixVersion.Schema,
            plan.RecipeId,
            plan.ApplicationAlias,
            sufficiency,
            attempts.Count(value => value.Warmup),
            measured.Length,
            evaluated.Length,
            measured.Count(value => value.Status == MatrixAttemptStatus.Blocked),
            measured.Count(value => value.Status == MatrixAttemptStatus.Failed),
            cleanupFailures,
            stableFingerprint,
            fingerprintStable,
            score,
            coverage,
            confidence,
            dimensions,
            findings,
            failures,
            decision);
    }

    private static MatrixEvidenceSufficiency DetermineSufficiency(
        IReadOnlyList<MatrixAttemptRecord> measured,
        IReadOnlyList<MatrixAttemptRecord> evaluated,
        MatrixSufficiencyProfile profile,
        bool fingerprintStable,
        MatrixMetricDistribution score,
        MatrixMetricDistribution coverage,
        MatrixMetricDistribution confidence,
        IReadOnlyList<MatrixDimensionDistribution> dimensions,
        IReadOnlyList<MatrixFindingFrequency> findings,
        int cleanupFailures,
        IReadOnlyList<AdapterRecommendationKind> recommendations)
    {
        if (measured.Count == 0)
        {
            return MatrixEvidenceSufficiency.NotEvaluated;
        }
        if (cleanupFailures > profile.MaximumCleanupFailures
            || evaluated.Count == 0
                && measured.Any(value =>
                    value.Status is MatrixAttemptStatus.Blocked
                        or MatrixAttemptStatus.Failed))
        {
            return MatrixEvidenceSufficiency.Blocked;
        }

        var critical = findings.Any(value =>
            value.MaximumSeverity == EvaluationFindingSeverity.Critical);
        var dimensionStable = dimensions.All(value =>
            value.Score.Range is null
            || value.Score.Range <= profile.MaximumDimensionRange);
        var sufficient = measured.Count >= profile.MinimumMeasuredAttempts
            && evaluated.Count >= profile.MinimumEvaluatedAttempts
            && (!profile.RequireStableFingerprint || fingerprintStable)
            && coverage.Median is int medianCoverage
                && medianCoverage >= profile.MinimumMedianCoverage
            && confidence.Minimum is int minimumConfidence
                && minimumConfidence >= profile.MinimumConfidence
            && score.Range is int scoreRange
                && scoreRange <= profile.MaximumScoreRange
            && dimensionStable
            && (profile.AllowCriticalFindings || !critical)
            && cleanupFailures <= profile.MaximumCleanupFailures
            && recommendations.Count == 1
            && recommendations[0] != AdapterRecommendationKind.InsufficientEvidence;
        return sufficient
            ? MatrixEvidenceSufficiency.Sufficient
            : MatrixEvidenceSufficiency.Insufficient;
    }

    private static MatrixDecision Decide(
        MatrixEvidenceSufficiency sufficiency,
        IReadOnlyList<MatrixFindingFrequency> findings,
        IReadOnlyList<AdapterRecommendationKind> recommendations,
        IReadOnlyList<MatrixAttemptRecord> evaluated)
    {
        var persistentCodes = findings
            .Where(value => value.Persistent)
            .Select(value => value.Code)
            .Distinct()
            .Order()
            .ToArray();
        if (sufficiency == MatrixEvidenceSufficiency.Blocked)
        {
            return Decision(
                MatrixDecisionKind.EnvironmentalBlocker,
                90,
                false,
                "MATRIX_ENVIRONMENT_BLOCKED",
                persistentCodes);
        }
        if (sufficiency != MatrixEvidenceSufficiency.Sufficient)
        {
            return Decision(
                MatrixDecisionKind.InsufficientEvidence,
                80,
                false,
                "MATRIX_EVIDENCE_INSUFFICIENT",
                persistentCodes);
        }

        var agentAccessError = findings.Any(value =>
            value.Persistent
            && value.Origin == EvaluationFindingOrigin.AgentAccess
            && value.MaximumSeverity >= EvaluationFindingSeverity.Error);
        if (agentAccessError)
        {
            return Decision(
                MatrixDecisionKind.AgentAccessCorrection,
                100,
                true,
                "MATRIX_AGENTACCESS_CORRECTION",
                persistentCodes);
        }
        if (persistentCodes.Contains(
                EvaluationFindingCode.SemanticAdapterExhausted))
        {
            return Decision(
                MatrixDecisionKind.FallbackPerceptionCandidate,
                90,
                true,
                "MATRIX_SEMANTIC_ADAPTER_EXHAUSTED",
                persistentCodes,
                requiresOwnerDecision: true);
        }

        var recommendation = recommendations.Single();
        var mapped = recommendation switch
        {
            AdapterRecommendationKind.None => MatrixDecisionKind.NoAdapter,
            AdapterRecommendationKind.AgentAccessCorrection =>
                MatrixDecisionKind.AgentAccessCorrection,
            AdapterRecommendationKind.ApplicationSemanticAdapter =>
                MatrixDecisionKind.ApplicationSemanticAdapter,
            AdapterRecommendationKind.LegacyAccessibilityAdapter =>
                MatrixDecisionKind.LegacyAccessibilityAdapter,
            AdapterRecommendationKind.UnsupportedSurface =>
                MatrixDecisionKind.UnsupportedSurface,
            AdapterRecommendationKind.FallbackPerceptionCandidate =>
                MatrixDecisionKind.FallbackPerceptionCandidate,
            _ => MatrixDecisionKind.InsufficientEvidence
        };
        var priority = mapped switch
        {
            MatrixDecisionKind.AgentAccessCorrection => 100,
            MatrixDecisionKind.FallbackPerceptionCandidate => 90,
            MatrixDecisionKind.UnsupportedSurface => 85,
            MatrixDecisionKind.LegacyAccessibilityAdapter => 75,
            MatrixDecisionKind.ApplicationSemanticAdapter => 70,
            MatrixDecisionKind.NoAdapter => 0,
            _ => 80
        };
        return Decision(
            mapped,
            priority,
            true,
            "MATRIX_RECOMMENDATION_STABLE",
            persistentCodes,
            requiresOwnerDecision: mapped
                == MatrixDecisionKind.FallbackPerceptionCandidate);
    }

    private static MatrixDecision Decision(
        MatrixDecisionKind kind,
        int priority,
        bool sufficient,
        string rationale,
        IReadOnlyList<EvaluationFindingCode> findings,
        bool requiresOwnerDecision = false) => new(
            kind,
            priority,
            sufficient,
            requiresOwnerDecision,
            rationale,
            findings);

    private static MatrixMetricDistribution Distribution(
        IEnumerable<int> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
        {
            return new MatrixMetricDistribution(0, null, null, null, null);
        }
        var minimum = sorted[0];
        var maximum = sorted[^1];
        var median = sorted.Length % 2 == 1
            ? sorted[sorted.Length / 2]
            : checked((int)Math.Round(
                (sorted[sorted.Length / 2 - 1]
                    + sorted[sorted.Length / 2]) / 2d,
                MidpointRounding.AwayFromZero));
        return new MatrixMetricDistribution(
            sorted.Length,
            minimum,
            median,
            maximum,
            maximum - minimum);
    }

    private static bool HasContiguousNumbers(
        IEnumerable<MatrixAttemptRecord> attempts)
    {
        var numbers = attempts.Select(value => value.AttemptNumber)
            .Order()
            .ToArray();
        return numbers.SequenceEqual(Enumerable.Range(1, numbers.Length));
    }

    private static void ValidateEvaluation(
        ApplicationScorecard application,
        AdapterRecommendation recommendation,
        EvaluationWeightProfile profile)
    {
        EvaluationValidators.ValidateApplicationScorecard(
            application,
            profile.ProfileId);
        EvaluationValidators.ValidateRecommendation(recommendation);
        var weights = profile.Dimensions.ToDictionary(value => value.Dimension);
        foreach (var dimension in application.Dimensions)
        {
            var expected = weights[dimension.Dimension];
            var expectedCoverage = checked((int)Math.Round(
                Math.Min(dimension.EligibleUnits, expected.TargetEvidenceUnits)
                    * 100d / expected.TargetEvidenceUnits,
                MidpointRounding.AwayFromZero));
            if (dimension.Weight != expected.Weight
                || dimension.Coverage != expectedCoverage)
            {
                throw Failure("MATRIX_ATTEMPT_EVALUATION_PROFILE_INVALID");
            }
        }
        var findingCodes = application.Findings.Select(value => value.Code)
            .Distinct()
            .Order()
            .ToArray();
        if (!recommendation.FindingCodes.SequenceEqual(findingCodes))
        {
            throw Failure("MATRIX_ATTEMPT_RECOMMENDATION_INVALID");
        }
    }

    private static MatrixContractException Failure(string code) =>
        new(code, "The matrix evidence cannot be summarized safely.");
}
