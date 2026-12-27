namespace AgentAccess.Evaluation.Contracts;

public static class MatrixValidators
{
    public static void ValidateRecipeCatalog(
        IReadOnlyList<MatrixApplicationRecipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        if (recipes.Count != Enum.GetValues<MatrixApplicationTarget>().Length
            || recipes.Count > AgentAccessMatrixVersion.MaximumApplications)
        {
            throw Failure("MATRIX_RECIPE_CATALOG_INVALID");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var targets = new HashSet<MatrixApplicationTarget>();
        MatrixApplicationTarget? previous = null;
        foreach (var recipe in recipes)
        {
            ValidateRecipe(recipe);
            if (!ids.Add(recipe.RecipeId)
                || !aliases.Add(recipe.ApplicationAlias)
                || !targets.Add(recipe.Target)
                || previous is not null
                    && (int)recipe.Target <= (int)previous.Value)
            {
                throw Failure("MATRIX_RECIPE_CATALOG_INVALID");
            }
            previous = recipe.Target;
        }
    }

    public static void ValidatePlan(
        MatrixPlan plan,
        IReadOnlyList<MatrixApplicationRecipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ValidateRecipeCatalog(recipes);
        if (!string.Equals(
                plan.SchemaVersion,
                AgentAccessMatrixVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(plan.PlanId)
            || !EvaluationValidators.IsCommitSha(plan.SourceCommitSha)
            || plan.SourcePackageId is not null
                && !EvaluationValidators.IsIdentifier(plan.SourcePackageId)
            || !string.Equals(
                plan.EvaluationSchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(plan.WeightProfileId)
            || !string.Equals(
                plan.RecipeCatalogVersion,
                AgentAccessMatrixVersion.RecipeCatalog,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(plan.SufficiencyProfileId)
            || plan.Applications is null
            || plan.Applications.Count is < 1
                or > AgentAccessMatrixVersion.MaximumApplications)
        {
            throw Failure("MATRIX_PLAN_INVALID");
        }

        var recipeById = recipes.ToDictionary(
            value => value.RecipeId,
            StringComparer.Ordinal);
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var recipeIds = new HashSet<string>(StringComparer.Ordinal);
        string? previousAlias = null;
        foreach (var application in plan.Applications)
        {
            ValidateApplicationPlan(application);
            if (!recipeById.TryGetValue(application.RecipeId, out var recipe)
                || !string.Equals(
                    recipe.ApplicationAlias,
                    application.ApplicationAlias,
                    StringComparison.Ordinal)
                || !aliases.Add(application.ApplicationAlias)
                || !recipeIds.Add(application.RecipeId)
                || previousAlias is not null
                    && string.CompareOrdinal(
                        previousAlias,
                        application.ApplicationAlias) >= 0)
            {
                throw Failure("MATRIX_PLAN_APPLICATION_INVALID");
            }
            previousAlias = application.ApplicationAlias;
        }
    }

    public static void ValidateSufficiencyProfile(
        MatrixSufficiencyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!string.Equals(
                profile.SchemaVersion,
                AgentAccessMatrixVersion.SufficiencyProfile,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(profile.ProfileId)
            || profile.MinimumMeasuredAttempts < 1
            || profile.MinimumMeasuredAttempts
                > AgentAccessMatrixVersion.MaximumAttemptsPerApplication
            || profile.MinimumEvaluatedAttempts < 1
            || profile.MinimumEvaluatedAttempts
                > profile.MinimumMeasuredAttempts
            || profile.MinimumMedianCoverage is < 1 or > 100
            || profile.MinimumConfidence is < 1 or > 100
            || profile.MaximumScoreRange is < 0 or > 100
            || profile.MaximumDimensionRange is < 0 or > 100
            || profile.MaximumCleanupFailures < 0
            || profile.MaximumCleanupFailures
                > AgentAccessMatrixVersion.MaximumAttemptsPerApplication)
        {
            throw Failure("MATRIX_SUFFICIENCY_PROFILE_INVALID");
        }
    }

    public static void ValidateAttempt(MatrixAttemptRecord attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (!string.Equals(
                attempt.SchemaVersion,
                AgentAccessMatrixVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(attempt.MatrixRunId)
            || !EvaluationValidators.IsIdentifier(attempt.AttemptId)
            || !EvaluationValidators.IsIdentifier(attempt.RecipeId)
            || !EvaluationValidators.IsAlias(attempt.ApplicationAlias)
            || attempt.AttemptNumber is < 1
                or > AgentAccessMatrixVersion.MaximumAttemptsPerApplication
            || !Enum.IsDefined(attempt.Status)
            || !Enum.IsDefined(attempt.FinalStage)
            || attempt.CompletedAtUtc < attempt.StartedAtUtc
            || attempt.DurationMs is < 0
                or > AgentAccessMatrixVersion.MaximumDurationMs
            || attempt.Failures is null
            || attempt.Failures.Count > AgentAccessMatrixVersion.MaximumFailuresPerAttempt
            || attempt.Failures.Any(value => !Enum.IsDefined(value))
            || attempt.Failures.Distinct().Count() != attempt.Failures.Count
            || !attempt.Failures.SequenceEqual(attempt.Failures.Order())
            || attempt.OwnedTarget && attempt.AttachedToExisting)
        {
            throw Failure("MATRIX_ATTEMPT_INVALID");
        }

        if (attempt.Status == MatrixAttemptStatus.Evaluated)
        {
            if (attempt.Application is null
                || attempt.Recommendation is null
                || !EvaluationValidators.IsIdentifier(attempt.EvaluationRunId)
                || attempt.Application.CollectionStatus
                    != EvaluationCollectionStatus.Evaluated
                || !string.Equals(
                    attempt.Application.ApplicationAlias,
                    attempt.ApplicationAlias,
                    StringComparison.Ordinal)
                || !string.Equals(
                    attempt.Recommendation.ApplicationAlias,
                    attempt.ApplicationAlias,
                    StringComparison.Ordinal)
                || attempt.FinalStage != MatrixAttemptStage.Completed)
            {
                throw Failure("MATRIX_ATTEMPT_EVALUATION_INVALID");
            }
            EvaluationValidators.ValidateApplicationScorecard(
                attempt.Application,
                attempt.Application.WeightProfileId);
            EvaluationValidators.ValidateRecommendation(attempt.Recommendation);
            var findingCodes = attempt.Application.Findings
                .Select(value => value.Code)
                .Distinct()
                .Order()
                .ToArray();
            if (!attempt.Recommendation.FindingCodes.SequenceEqual(findingCodes))
            {
                throw Failure("MATRIX_ATTEMPT_EVALUATION_INVALID");
            }
        }
        else if (attempt.Application is not null
            || attempt.Recommendation is not null
            || attempt.EvaluationRunId is not null)
        {
            throw Failure("MATRIX_ATTEMPT_EVALUATION_INVALID");
        }

        if (!attempt.CleanupSucceeded
            && !attempt.Failures.Contains(MatrixFailureCode.CleanupFailed))
        {
            throw Failure("MATRIX_ATTEMPT_CLEANUP_INVALID");
        }
        if (attempt.Status == MatrixAttemptStatus.NotRun
            && (attempt.FinalStage != MatrixAttemptStage.Planned
                || attempt.Failures.Count != 0
                || attempt.AttachedToExisting
                || attempt.OwnedTarget
                || !attempt.CleanupSucceeded
                || attempt.DurationMs != 0)
            || attempt.Status is MatrixAttemptStatus.Blocked
                    or MatrixAttemptStatus.Failed
                && (attempt.Failures.Count == 0
                    || attempt.FinalStage is MatrixAttemptStage.Planned
                        or MatrixAttemptStage.Completed))
        {
            throw Failure("MATRIX_ATTEMPT_LIFECYCLE_INVALID");
        }
    }

    public static void ValidateRunSummary(
        MatrixRunSummary summary,
        MatrixSufficiencyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ValidateSufficiencyProfile(profile);
        if (!string.Equals(
                summary.SchemaVersion,
                AgentAccessMatrixVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(summary.MatrixRunId)
            || !EvaluationValidators.IsIdentifier(summary.MatrixPlanId)
            || !EvaluationValidators.IsCommitSha(summary.SourceCommitSha)
            || summary.SourcePackageId is not null
                && !EvaluationValidators.IsIdentifier(summary.SourcePackageId)
            || !string.Equals(
                summary.EvaluationSchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(summary.WeightProfileId)
            || !string.Equals(
                summary.RecipeCatalogVersion,
                AgentAccessMatrixVersion.RecipeCatalog,
                StringComparison.Ordinal)
            || !string.Equals(
                summary.SufficiencyProfileId,
                profile.ProfileId,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsSha256(summary.MatrixPlanHash)
            || !EvaluationValidators.IsSha256(summary.SufficiencyProfileHash)
            || !EvaluationValidators.IsSha256(summary.AttemptSetHash)
            || summary.CompletedAtUtc < summary.StartedAtUtc
            || summary.Applications is null
            || summary.Applications.Count is < 1
                or > AgentAccessMatrixVersion.MaximumApplications)
        {
            throw Failure("MATRIX_RUN_SUMMARY_INVALID");
        }

        var aliases = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (var application in summary.Applications)
        {
            ValidateApplicationSummary(application, profile);
            if (!aliases.Add(application.ApplicationAlias)
                || previous is not null
                    && string.CompareOrdinal(
                        previous,
                        application.ApplicationAlias) >= 0)
            {
                throw Failure("MATRIX_RUN_SUMMARY_INVALID");
            }
            previous = application.ApplicationAlias;
        }
    }

    public static void ValidateComparison(MatrixComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        if (!string.Equals(
                comparison.SchemaVersion,
                AgentAccessMatrixVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(comparison.BaselineMatrixRunId)
            || !EvaluationValidators.IsIdentifier(comparison.CandidateMatrixRunId)
            || !EvaluationValidators.IsIdentifier(comparison.SufficiencyProfileId)
            || !EvaluationValidators.IsSha256(
                comparison.BaselineAttemptSetHash)
            || !EvaluationValidators.IsSha256(
                comparison.CandidateAttemptSetHash)
            || !Enum.IsDefined(comparison.Classification)
            || comparison.Applications is null
            || comparison.Applications.Count is < 1
                or > AgentAccessMatrixVersion.MaximumApplications)
        {
            throw Failure("MATRIX_COMPARISON_INVALID");
        }

        string? previous = null;
        foreach (var application in comparison.Applications)
        {
            if (!EvaluationValidators.IsAlias(application.ApplicationAlias)
                || !Enum.IsDefined(application.Classification)
                || application.MedianScoreDelta is < -100 or > 100
                || application.MedianCoverageDelta is < -100 or > 100
                || application.MinimumConfidenceDelta is < -100 or > 100
                || !DistinctOrdered(application.NewPersistentFindings)
                || !DistinctOrdered(application.ResolvedPersistentFindings)
                || previous is not null
                    && string.CompareOrdinal(
                        previous,
                        application.ApplicationAlias) >= 0)
            {
                throw Failure("MATRIX_COMPARISON_INVALID");
            }
            if (application.Dimensions is null || application.NewFindingIdentities is null
                || application.ResolvedFindingIdentities is null
                || application.Dimensions.Count != 0 && !application.Dimensions.Select(value => value.Dimension)
                    .SequenceEqual(Enum.GetValues<AccessibilityDimension>().Order())
                || application.Classification != ScoreComparisonKind.NotComparable && application.Dimensions.Count == 0)
                throw Failure("MATRIX_COMPARISON_INVALID");
            foreach (var dimension in application.Dimensions)
            {
                if (!Enum.IsDefined(dimension.Dimension) || !Enum.IsDefined(dimension.Classification)
                    || dimension.BaselineMedianScore is < 0 or > 100 || dimension.CandidateMedianScore is < 0 or > 100
                    || dimension.MedianScoreDelta != dimension.CandidateMedianScore - dimension.BaselineMedianScore
                    || dimension.ScoreRangeDelta is < -100 or > 100
                    || dimension.MedianCoverageDelta is < -100 or > 100
                    || dimension.MinimumConfidenceDelta is < -100 or > 100)
                    throw Failure("MATRIX_COMPARISON_INVALID");
            }
            ValidateFindingIdentities(application.NewFindingIdentities);
            ValidateFindingIdentities(application.ResolvedFindingIdentities);
            previous = application.ApplicationAlias;
        }
    }

    private static void ValidateFindingIdentities(IReadOnlyList<MatrixFindingIdentity> identities)
    {
        if (identities.Count > AgentAccessMatrixVersion.MaximumFindingFrequencies
            || identities.Any(value => value is null || !Enum.IsDefined(value.Code)
                || !Enum.IsDefined(value.Origin) || !Enum.IsDefined(value.MaximumSeverity))
            || identities.Select(value => (value.Code, value.Origin)).Distinct().Count() != identities.Count
            || !identities.SequenceEqual(identities.OrderBy(value => value.Code)
                .ThenBy(value => value.Origin).ThenBy(value => value.MaximumSeverity)))
            throw Failure("MATRIX_COMPARISON_INVALID");
    }

    public static void ValidateAttemptLedger(MatrixAttemptLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        if (!string.Equals(
                ledger.SchemaVersion,
                AgentAccessMatrixVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(ledger.MatrixRunId)
            || !EvaluationValidators.IsIdentifier(ledger.MatrixPlanId)
            || !EvaluationValidators.IsCommitSha(ledger.SourceCommitSha)
            || ledger.SourcePackageId is not null
                && !EvaluationValidators.IsIdentifier(ledger.SourcePackageId)
            || !string.Equals(
                ledger.EvaluationSchemaVersion,
                AgentAccessEvaluationVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(ledger.WeightProfileId)
            || !string.Equals(
                ledger.RecipeCatalogVersion,
                AgentAccessMatrixVersion.RecipeCatalog,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(ledger.SufficiencyProfileId)
            || !EvaluationValidators.IsSha256(ledger.MatrixPlanHash)
            || !EvaluationValidators.IsSha256(ledger.SufficiencyProfileHash)
            || ledger.Entries is null
            || ledger.Entries.Count > AgentAccessMatrixVersion.MaximumTotalAttempts)
        {
            throw Failure("MATRIX_ATTEMPT_LEDGER_INVALID");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        MatrixAttemptRecord? previous = null;
        foreach (var entry in ledger.Entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ValidateAttempt(entry.Attempt);
            if (!EvaluationValidators.IsSha256(entry.AttemptHash)
                || entry.PreviousAttemptHash is not null
                    && !EvaluationValidators.IsSha256(
                        entry.PreviousAttemptHash)
                || !string.Equals(
                    entry.Attempt.MatrixRunId,
                    ledger.MatrixRunId,
                    StringComparison.Ordinal)
                || !ids.Add(entry.Attempt.AttemptId)
                || previous is not null
                    && CompareAttempts(previous, entry.Attempt) >= 0)
            {
                throw Failure("MATRIX_ATTEMPT_LEDGER_INVALID");
            }
            previous = entry.Attempt;
        }
    }

    private static void ValidateRecipe(MatrixApplicationRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (!string.Equals(
                recipe.SchemaVersion,
                AgentAccessMatrixVersion.Schema,
                StringComparison.Ordinal)
            || !string.Equals(
                recipe.CatalogVersion,
                AgentAccessMatrixVersion.RecipeCatalog,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(recipe.RecipeId)
            || !EvaluationValidators.IsAlias(recipe.ApplicationAlias)
            || !Enum.IsDefined(recipe.Target)
            || !Enum.IsDefined(recipe.ActivationMode)
            || !Enum.IsDefined(recipe.OwnershipPolicy)
            || recipe.ReadyTimeoutMs is < 1_000
                or > AgentAccessMatrixVersion.MaximumDurationMs
            || recipe.ShutdownTimeoutMs is < 1_000 or > 60_000
            || recipe.AllowMutation
                != (recipe.Target == MatrixApplicationTarget.SampleTarget)
            || recipe.ActivationMode == MatrixActivationMode.AttachOnly
                && (recipe.AllowLaunch || !recipe.AllowAttachToExisting)
            || !recipe.AllowLaunch
                && recipe.OwnershipPolicy
                    != MatrixOwnershipPolicy.NeverOwnExisting
            || recipe.OwnershipPolicy
                == MatrixOwnershipPolicy.OwnLaunchedProcessOnly
                && !recipe.AllowLaunch)
        {
            throw Failure("MATRIX_RECIPE_INVALID");
        }
    }

    private static void ValidateApplicationPlan(MatrixApplicationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!EvaluationValidators.IsIdentifier(plan.RecipeId)
            || !EvaluationValidators.IsAlias(plan.ApplicationAlias)
            || plan.WarmupAttempts is < 0 or > 2
            || plan.MeasuredAttempts < 1
            || plan.MeasuredAttempts
                > AgentAccessMatrixVersion.MaximumAttemptsPerApplication
            || plan.MaximumAttempts < plan.MeasuredAttempts
            || plan.MaximumAttempts
                > AgentAccessMatrixVersion.MaximumAttemptsPerApplication
            || plan.WarmupAttempts + plan.MaximumAttempts
                > AgentAccessMatrixVersion.MaximumAttemptsPerApplication
            || plan.PerAttemptTimeoutMs is < 1_000
                or > AgentAccessMatrixVersion.MaximumDurationMs)
        {
            throw Failure("MATRIX_PLAN_APPLICATION_INVALID");
        }
    }

    public static void ValidateApplicationSummary(
        MatrixApplicationSummary value,
        MatrixSufficiencyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(value);
        var totalAttempts = value.WarmupAttempts + value.MeasuredAttempts;
        if (!string.Equals(
                value.SchemaVersion,
                AgentAccessMatrixVersion.Schema,
                StringComparison.Ordinal)
            || !EvaluationValidators.IsIdentifier(value.RecipeId)
            || !EvaluationValidators.IsAlias(value.ApplicationAlias)
            || !Enum.IsDefined(value.Sufficiency)
            || value.WarmupAttempts is < 0 or > 2
            || value.MeasuredAttempts is < 0
                or > AgentAccessMatrixVersion.MaximumAttemptsPerApplication
            || value.EvaluatedAttempts < 0
            || value.BlockedAttempts < 0
            || value.FailedAttempts < 0
            || value.EvaluatedAttempts + value.BlockedAttempts
                + value.FailedAttempts > value.MeasuredAttempts
            || totalAttempts > AgentAccessMatrixVersion.MaximumAttemptsPerApplication
            || value.CleanupFailures < 0
            || value.CleanupFailures > totalAttempts
            || value.StableApplicationFingerprint is not null
                && !EvaluationValidators.IsSha256(
                    value.StableApplicationFingerprint)
            || value.FingerprintStable
                != (value.StableApplicationFingerprint is not null)
            || value.Dimensions is null
            || value.Dimensions.Count
                != Enum.GetValues<AccessibilityDimension>().Length
            || !value.Dimensions.Select(item => item.Dimension)
                .SequenceEqual(Enum.GetValues<AccessibilityDimension>())
            || value.Findings is null
            || value.Findings.Count
                > AgentAccessMatrixVersion.MaximumFindingFrequencies
            || value.Failures is null
            || value.Failures.Any(item => !Enum.IsDefined(item))
            || value.Failures.Distinct().Count() != value.Failures.Count
            || !value.Failures.SequenceEqual(value.Failures.Order()))
        {
            throw Failure("MATRIX_APPLICATION_SUMMARY_INVALID");
        }

        ValidateDistribution(value.Score);
        ValidateDistribution(value.Coverage);
        ValidateDistribution(value.Confidence);
        foreach (var dimension in value.Dimensions)
        {
            ValidateDistribution(dimension.Score);
            ValidateDistribution(dimension.Coverage);
            ValidateDistribution(dimension.Confidence);
        }

        foreach (var finding in value.Findings)
        {
            if (!Enum.IsDefined(finding.Code)
                || !Enum.IsDefined(finding.Origin)
                || !Enum.IsDefined(finding.MaximumSeverity)
                || finding.AttemptCount < 1
                || finding.AttemptCount > value.EvaluatedAttempts
                || finding.EvaluatedAttemptCount != value.EvaluatedAttempts
                || finding.Persistent
                    != (value.EvaluatedAttempts > 0
                        && finding.AttemptCount == value.EvaluatedAttempts)
                || finding.Intermittent
                    != (finding.AttemptCount > 0
                        && finding.AttemptCount < value.EvaluatedAttempts))
            {
                throw Failure("MATRIX_FINDING_FREQUENCY_INVALID");
            }
        }

        ValidateDecision(value.Decision, value.Sufficiency);
        if (value.Sufficiency == MatrixEvidenceSufficiency.Sufficient)
        {
            var insufficient = value.MeasuredAttempts
                    < profile.MinimumMeasuredAttempts
                || value.EvaluatedAttempts < profile.MinimumEvaluatedAttempts
                || profile.RequireStableFingerprint && !value.FingerprintStable
                || value.Coverage.Median is not int medianCoverage
                || medianCoverage < profile.MinimumMedianCoverage
                || value.Confidence.Minimum is not int minimumConfidence
                || minimumConfidence < profile.MinimumConfidence
                || value.Score.Range is not int scoreRange
                || scoreRange > profile.MaximumScoreRange
                || value.Dimensions.Any(item =>
                    item.Score.Range is int range
                    && range > profile.MaximumDimensionRange)
                || !profile.AllowCriticalFindings
                    && value.Findings.Any(item =>
                        item.MaximumSeverity
                            == EvaluationFindingSeverity.Critical)
                || value.CleanupFailures > profile.MaximumCleanupFailures;
            if (insufficient)
            {
                throw Failure("MATRIX_SUFFICIENCY_INCONSISTENT");
            }
        }
    }

    private static void ValidateDecision(
        MatrixDecision decision,
        MatrixEvidenceSufficiency sufficiency)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (!Enum.IsDefined(decision.Kind)
            || decision.Priority is < 0 or > 100
            || !EvaluationValidators.IsIdentifier(decision.RationaleCode)
            || !DistinctOrdered(decision.PersistentFindingCodes)
            || decision.EvidenceSufficient
                != (sufficiency == MatrixEvidenceSufficiency.Sufficient)
            || decision.RequiresOwnerDecision
                != (decision.Kind
                    == MatrixDecisionKind.FallbackPerceptionCandidate)
            || sufficiency != MatrixEvidenceSufficiency.Sufficient
                && decision.Kind is not (
                    MatrixDecisionKind.InsufficientEvidence
                    or MatrixDecisionKind.EnvironmentalBlocker))
        {
            throw Failure("MATRIX_DECISION_INVALID");
        }
    }

    private static void ValidateDistribution(MatrixMetricDistribution value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Count < 0
            || value.Count > AgentAccessMatrixVersion.MaximumAttemptsPerApplication)
        {
            throw Failure("MATRIX_DISTRIBUTION_INVALID");
        }
        if (value.Count == 0)
        {
            if (value.Minimum is not null
                || value.Median is not null
                || value.Maximum is not null
                || value.Range is not null)
            {
                throw Failure("MATRIX_DISTRIBUTION_INVALID");
            }
            return;
        }
        if (value.Minimum is not (>= 0 and <= 100)
            || value.Median is not (>= 0 and <= 100)
            || value.Maximum is not (>= 0 and <= 100)
            || value.Range is not (>= 0 and <= 100)
            || value.Minimum.Value > value.Median.Value
            || value.Median.Value > value.Maximum.Value
            || value.Range.Value
                != value.Maximum.Value - value.Minimum.Value)
        {
            throw Failure("MATRIX_DISTRIBUTION_INVALID");
        }
    }

    private static bool DistinctOrdered<T>(IReadOnlyList<T>? values)
        where T : struct, Enum =>
        values is not null
        && values.All(value => Enum.IsDefined(value))
        && values.Distinct().Count() == values.Count
        && values.SequenceEqual(values.Order());

    private static int CompareAttempts(
        MatrixAttemptRecord left,
        MatrixAttemptRecord right)
    {
        var alias = string.CompareOrdinal(
            left.ApplicationAlias,
            right.ApplicationAlias);
        if (alias != 0) return alias;
        var phase = (left.Warmup ? 0 : 1).CompareTo(
            right.Warmup ? 0 : 1);
        if (phase != 0) return phase;
        var number = left.AttemptNumber.CompareTo(right.AttemptNumber);
        if (number != 0) return number;
        return string.CompareOrdinal(left.AttemptId, right.AttemptId);
    }

    private static MatrixContractException Failure(string code) =>
        new(code, "The matrix document violates its bounded contract.");
}

public sealed class MatrixContractException : Exception
{
    public MatrixContractException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
