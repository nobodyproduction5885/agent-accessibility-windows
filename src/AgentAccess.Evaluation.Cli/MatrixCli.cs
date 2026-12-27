using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;
using AgentAccess.Evaluation.Matrix;
using AgentAccess.Evaluation.Matrix.Windows;

internal static class MatrixCli
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            return args[0] switch
            {
                "matrix-validate" when args.Length == 3 =>
                    await ValidateAsync(args).ConfigureAwait(false),
                "matrix-run" when args.Length is 6 or 7 =>
                    await ExecuteAsync(args, resume: false).ConfigureAwait(false),
                "matrix-resume" when args.Length is 6 or 7 =>
                    await ExecuteAsync(args, resume: true).ConfigureAwait(false),
                "matrix-aggregate" when args.Length is 6 or 7 =>
                    await AggregateAsync(args).ConfigureAwait(false),
                "matrix-compare" when args.Length is 10 or 11 =>
                    await CompareAsync(args).ConfigureAwait(false),
                _ => Usage()
            };
        }
        catch (MatrixContractException ex)
        {
            Console.Error.WriteLine(ex.ErrorCode);
            return 1;
        }
        catch (EvaluationContractException ex)
        {
            Console.Error.WriteLine(ex.ErrorCode);
            return 1;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidOperationException)
        {
            Console.Error.WriteLine("MATRIX_CLI_IO_FAILED");
            return 1;
        }
        catch
        {
            Console.Error.WriteLine("MATRIX_CLI_FAILED");
            return 1;
        }
    }

    private static async Task<int> ValidateAsync(string[] args)
    {
        var (plan, profile, evaluationProfile) = await ReadInputsAsync(
            args[1],
            args[2]).ConfigureAwait(false);
        MatrixValidators.ValidatePlan(plan, FixedMatrixRecipeCatalog.Create());
        MatrixValidators.ValidateSufficiencyProfile(profile);
        EvaluationValidators.ValidateWeightProfile(evaluationProfile);
        Console.WriteLine("MATRIX_VALIDATE_OK");
        return 0;
    }

    private static async Task<int> ExecuteAsync(string[] args, bool resume)
    {
        EvaluationCliFiles.RequireDistinctPaths(
            args.Length == 7
                ? [args[1], args[2], args[4], args[5], args[6]]
                : [args[1], args[2], args[4], args[5]]);
        var (plan, profile, evaluationProfile) = await ReadInputsAsync(
            args[1],
            args[2]).ConfigureAwait(false);
        var matrixRunId = args[3];
        if (!EvaluationValidators.IsIdentifier(matrixRunId))
        {
            throw Failure("MATRIX_RUN_ID_INVALID");
        }

        MatrixAttemptLedger? priorLedger = null;
        IReadOnlyList<MatrixAttemptRecord> priorAttempts = [];
        if (resume)
        {
            priorLedger = EvaluationJson.Deserialize<MatrixAttemptLedger>(
                await EvaluationCliFiles.ReadBoundedAsync(args[4])
                    .ConfigureAwait(false));
            if (!string.Equals(
                    priorLedger.MatrixRunId,
                    matrixRunId,
                    StringComparison.Ordinal))
            {
                throw Failure("MATRIX_RESUME_BINDING_INVALID");
            }
            priorAttempts = MatrixAttemptIntegrity.ReadAttempts(
                priorLedger,
                plan,
                profile);
        }
        else if (EvaluationCliFiles.ExistsRegular(args[4])
            || EvaluationCliFiles.ExistsRegular(args[5])
            || args.Length == 7
                && EvaluationCliFiles.ExistsRegular(args[6]))
        {
            throw Failure("MATRIX_RUN_OUTPUT_EXISTS");
        }

        var persisted = priorAttempts.ToList();
        var orchestrator = new MatrixRunOrchestrator();
        var result = await orchestrator.RunAsync(
            matrixRunId,
            plan,
            profile,
            evaluationProfile,
            priorAttempts,
            (recipe, targetBinding, evaluationRunId, cancellationToken) =>
                EvaluateAsync(
                    plan,
                    recipe,
                    targetBinding,
                    evaluationRunId,
                    evaluationProfile,
                    cancellationToken),
            async (attempt, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                persisted.Add(attempt);
                var ledger = MatrixAttemptIntegrity.CreateLedger(
                    matrixRunId,
                    plan,
                    profile,
                    persisted);
                await EvaluationCliFiles.WriteAtomicAsync(
                    args[4],
                    EvaluationJson.Serialize(ledger, writeIndented: true))
                    .ConfigureAwait(false);
            }).ConfigureAwait(false);
        var finalLedger = MatrixAttemptIntegrity.CreateLedger(
            matrixRunId,
            plan,
            profile,
            result.Attempts);
        MatrixReportValidator.ValidateSummary(
            result.Summary,
            plan,
            profile,
            evaluationProfile,
            FixedMatrixRecipeCatalog.Create(),
            result.Attempts);
        await EvaluationCliFiles.WriteAtomicAsync(
            args[4],
            EvaluationJson.Serialize(finalLedger, writeIndented: true))
            .ConfigureAwait(false);
        await EvaluationCliFiles.WriteAtomicAsync(
            args[5],
            EvaluationJson.Serialize(result.Summary, writeIndented: true))
            .ConfigureAwait(false);
        if (args.Length == 7)
        {
            await EvaluationCliFiles.WriteAtomicTextAsync(
                args[6],
                MatrixReportFormatter.ToMarkdown(result.Summary))
                .ConfigureAwait(false);
        }
        Console.WriteLine(resume ? "MATRIX_RESUME_OK" : "MATRIX_RUN_OK");
        return 0;
    }

    private static async Task<int> AggregateAsync(string[] args)
    {
        EvaluationCliFiles.RequireDistinctPaths(
            args.Length == 7
                ? [args[1], args[2], args[4], args[5], args[6]]
                : [args[1], args[2], args[4], args[5]]);
        var (plan, profile, evaluationProfile) = await ReadInputsAsync(
            args[1],
            args[2]).ConfigureAwait(false);
        var matrixRunId = args[3];
        var ledger = EvaluationJson.Deserialize<MatrixAttemptLedger>(
            await EvaluationCliFiles.ReadBoundedAsync(args[4])
                .ConfigureAwait(false));
        if (!string.Equals(
                matrixRunId,
                ledger.MatrixRunId,
                StringComparison.Ordinal))
        {
            throw Failure("MATRIX_AGGREGATE_BINDING_INVALID");
        }
        var attempts = MatrixAttemptIntegrity.ReadAttempts(ledger, plan, profile);
        var recipes = FixedMatrixRecipeCatalog.Create();
        var summary = MatrixSufficiencyEvaluator.Summarize(
            matrixRunId,
            plan,
            profile,
            evaluationProfile,
            recipes,
            attempts);
        MatrixReportValidator.ValidateSummary(
            summary,
            plan,
            profile,
            evaluationProfile,
            recipes,
            attempts);
        await EvaluationCliFiles.WriteAtomicAsync(
            args[5],
            EvaluationJson.Serialize(summary, writeIndented: true))
            .ConfigureAwait(false);
        if (args.Length == 7)
        {
            await EvaluationCliFiles.WriteAtomicTextAsync(
                args[6],
                MatrixReportFormatter.ToMarkdown(summary)).ConfigureAwait(false);
        }
        Console.WriteLine("MATRIX_AGGREGATE_OK");
        return 0;
    }

    private static async Task<int> CompareAsync(string[] args)
    {
        // Read-only inputs may be shared. Outputs must never alias any input or each other.
        var inputs = args.Skip(1).Take(8).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
        EvaluationCliFiles.RequireDistinctPaths(inputs.Concat(args.Skip(9)).ToArray());
        var (baselinePlan, baselineProfile, evaluationProfile) = await ReadInputsAsync(args[1], args[2]).ConfigureAwait(false);
        var (candidatePlan, candidateProfile, _) = await ReadInputsAsync(args[5], args[6]).ConfigureAwait(false);
        var baselineLedger = EvaluationJson.Deserialize<MatrixAttemptLedger>(
            await EvaluationCliFiles.ReadBoundedAsync(args[3]).ConfigureAwait(false));
        var baseline = EvaluationJson.Deserialize<MatrixRunSummary>(
            await EvaluationCliFiles.ReadBoundedAsync(args[4]).ConfigureAwait(false));
        var candidateLedger = EvaluationJson.Deserialize<MatrixAttemptLedger>(
            await EvaluationCliFiles.ReadBoundedAsync(args[7]).ConfigureAwait(false));
        var candidate = EvaluationJson.Deserialize<MatrixRunSummary>(
            await EvaluationCliFiles.ReadBoundedAsync(args[8]).ConfigureAwait(false));
        var comparison = MatrixSummaryComparer.CompareEvidence(
            baselinePlan, baselineProfile, baselineLedger, baseline,
            candidatePlan, candidateProfile, candidateLedger, candidate, evaluationProfile);
        await EvaluationCliFiles.WriteAtomicAsync(args[9],
            EvaluationJson.Serialize(comparison, writeIndented: true)).ConfigureAwait(false);
        if (args.Length == 11)
            await EvaluationCliFiles.WriteAtomicTextAsync(args[10],
                MatrixReportFormatter.ToMarkdown(comparison)).ConfigureAwait(false);
        Console.WriteLine("MATRIX_COMPARE_OK");
        return comparison.Classification == ScoreComparisonKind.NotComparable
            ? 1
            : 0;
    }

    private static async Task<MatrixAttemptEvaluation> EvaluateAsync(
        MatrixPlan matrixPlan,
        MatrixApplicationRecipe recipe,
        ExactTargetBinding targetBinding,
        string evaluationRunId,
        EvaluationWeightProfile evaluationProfile,
        CancellationToken cancellationToken)
    {
        var evaluationPlan = new EvaluationPlan(
            AgentAccessEvaluationVersion.Schema,
            EvaluationValidators.HashIdentity(
                matrixPlan.PlanId,
                recipe.ApplicationAlias,
                evaluationRunId),
            evaluationProfile.ProfileId,
            matrixPlan.SourceCommitSha,
            matrixPlan.SourcePackageId,
            DateTimeOffset.UtcNow,
            new EvaluationPrivacyPolicy(),
            [new EvaluationScenarioPlan(
                EvaluationValidators.HashIdentity(
                    recipe.ApplicationAlias,
                    evaluationRunId),
                recipe.ApplicationAlias,
                ApplicationFingerprint: null,
                recipe.AllowMutation
                    ? ScenarioMutationPolicy.SampleTargetOnly
                    : ScenarioMutationPolicy.ReadOnly,
                Enum.GetValues<AccessibilityDimension>(),
                MaximumElements: 1_200,
                MaximumDurationMs: 60_000)]);
        var evidence = await EvaluationLiveRunner.RunAsync(
            evaluationPlan,
            evaluationRunId,
            cancellationToken,
            targetBinding).ConfigureAwait(false);
        var report = AccessibilityScorer.ScoreRun(evidence, evaluationProfile);
        EvaluationReportValidator.Validate(report, evaluationProfile);
        return new MatrixAttemptEvaluation(
            report.Applications.Single(),
            report.Recommendations.Single());
    }

    private static async Task<(
        MatrixPlan Plan,
        MatrixSufficiencyProfile Profile,
        EvaluationWeightProfile EvaluationProfile)> ReadInputsAsync(
            string planPath,
            string profilePath)
    {
        var plan = EvaluationJson.Deserialize<MatrixPlan>(
            await EvaluationCliFiles.ReadBoundedAsync(planPath)
                .ConfigureAwait(false));
        var profile = EvaluationJson.Deserialize<MatrixSufficiencyProfile>(
            await EvaluationCliFiles.ReadBoundedAsync(profilePath)
                .ConfigureAwait(false));
        var evaluationProfile = DefaultEvaluationWeights.Create();
        MatrixValidators.ValidatePlan(plan, FixedMatrixRecipeCatalog.Create());
        MatrixValidators.ValidateSufficiencyProfile(profile);
        if (!string.Equals(
                plan.SufficiencyProfileId,
                profile.ProfileId,
                StringComparison.Ordinal)
            || !string.Equals(
                plan.WeightProfileId,
                evaluationProfile.ProfileId,
                StringComparison.Ordinal))
        {
            throw Failure("MATRIX_PROFILE_BINDING_INVALID");
        }
        return (plan, profile, evaluationProfile);
    }

    private static int Usage()
    {
        Console.Error.WriteLine("MATRIX_CLI_USAGE_INVALID");
        return 2;
    }

    private static MatrixContractException Failure(string code) => new(
        code,
        "The matrix CLI request is invalid.");
}
