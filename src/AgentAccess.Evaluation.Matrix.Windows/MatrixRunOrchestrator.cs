using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix.Windows;

public sealed class MatrixRunOrchestrator
{
    private readonly Func<MatrixApplicationTarget, CancellationToken, Task<FixedMatrixTargetActivator.MatrixActivationOutcome>> _activate;

    public MatrixRunOrchestrator(FixedMatrixTargetActivator? activator = null)
    {
        _activate = (activator ?? new FixedMatrixTargetActivator()).ActivateAsync;
    }

    internal MatrixRunOrchestrator(Func<MatrixApplicationTarget, CancellationToken,
        Task<FixedMatrixTargetActivator.MatrixActivationOutcome>> activate)
    {
        _activate = activate;
    }

    internal async Task<MatrixRunResult> RunAsync(
        string matrixRunId,
        MatrixPlan plan,
        MatrixSufficiencyProfile sufficiencyProfile,
        EvaluationWeightProfile evaluationProfile,
        IReadOnlyList<MatrixAttemptRecord> existingAttempts,
        MatrixAttemptEvaluator evaluator,
        Func<MatrixAttemptRecord, CancellationToken, Task>? persistAttempt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(existingAttempts);
        ArgumentNullException.ThrowIfNull(evaluator);
        var recipes = FixedMatrixRecipeCatalog.Create();
        MatrixValidators.ValidatePlan(plan, recipes);
        MatrixValidators.ValidateSufficiencyProfile(sufficiencyProfile);
        EvaluationValidators.ValidateWeightProfile(evaluationProfile);
        if (!EvaluationValidators.IsIdentifier(matrixRunId)
            || !string.Equals(
                plan.SufficiencyProfileId,
                sufficiencyProfile.ProfileId,
                StringComparison.Ordinal)
            || !string.Equals(
                plan.WeightProfileId,
                evaluationProfile.ProfileId,
                StringComparison.Ordinal))
        {
            throw Failure("MATRIX_RUN_BINDING_INVALID");
        }

        var attempts = existingAttempts.ToList();
        _ = MatrixSufficiencyEvaluator.Summarize(
            matrixRunId,
            plan,
            sufficiencyProfile,
            evaluationProfile,
            recipes,
            attempts);
        var completed = attempts.ToDictionary(
            value => (value.ApplicationAlias, value.Warmup, value.AttemptNumber));
        var recipesById = recipes.ToDictionary(
            value => value.RecipeId,
            StringComparer.Ordinal);

        foreach (var application in plan.Applications)
        {
            var recipe = recipesById[application.RecipeId];
            for (var warmupNumber = 1;
                warmupNumber <= application.WarmupAttempts;
                warmupNumber++)
            {
                await RunMissingAttemptAsync(
                    recipe,
                    application,
                    warmup: true,
                    warmupNumber).ConfigureAwait(false);
            }
            for (var measuredNumber = 1;
                measuredNumber <= application.MaximumAttempts;
                measuredNumber++)
            {
                var priorMeasured = attempts.Where(value => value.ApplicationAlias == application.ApplicationAlias
                    && !value.Warmup && value.AttemptNumber < measuredNumber)
                    .OrderBy(value => value.AttemptNumber).ToArray();
                if (!MatrixRetryPolicy.ShouldRunNext(application, priorMeasured)) break;
                await RunMissingAttemptAsync(
                    recipe,
                    application,
                    warmup: false,
                    measuredNumber).ConfigureAwait(false);
            }
        }

        var ordered = attempts
            .OrderBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .ThenBy(value => value.Warmup ? 0 : 1)
            .ThenBy(value => value.AttemptNumber)
            .ToArray();
        var summary = MatrixSufficiencyEvaluator.Summarize(
            matrixRunId,
            plan,
            sufficiencyProfile,
            evaluationProfile,
            recipes,
            ordered);
        return new MatrixRunResult(ordered, summary);

        async Task RunMissingAttemptAsync(
            MatrixApplicationRecipe recipe,
            MatrixApplicationPlan application,
            bool warmup,
            int number)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (application.ApplicationAlias, warmup, number);
            if (completed.ContainsKey(key)) return;

            var attempt = await RunAttemptAsync(
                matrixRunId,
                plan,
                recipe,
                application,
                warmup,
                number,
                evaluator,
                cancellationToken).ConfigureAwait(false);
            MatrixValidators.ValidateAttempt(attempt);
            attempts.Add(attempt);
            completed.Add(key, attempt);
            if (persistAttempt is not null)
            {
                await persistAttempt(attempt, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task<MatrixAttemptRecord> RunAttemptAsync(
        string matrixRunId,
        MatrixPlan plan,
        MatrixApplicationRecipe recipe,
        MatrixApplicationPlan application,
        bool warmup,
        int number,
        MatrixAttemptEvaluator evaluator,
        CancellationToken cancellationToken)
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        deadline.CancelAfter(application.PerAttemptTimeoutMs);
        var failures = new HashSet<MatrixFailureCode>();
        var finalStage = MatrixAttemptStage.Availability;
        var status = MatrixAttemptStatus.Blocked;
        var cleanupSucceeded = true;
        var attached = false;
        var owned = false;
        string? evaluationRunId = null;
        ApplicationScorecard? scorecard = null;
        AdapterRecommendation? recommendation = null;
        FixedMatrixTargetActivator.MatrixTargetSession? session = null;
        try
        {
            var activation = await _activate(
                recipe.Target,
                deadline.Token).ConfigureAwait(false);
            finalStage = activation.FinalStage;
            foreach (var failure in activation.Failures) failures.Add(failure);
            cleanupSucceeded = activation.CleanupSucceeded;
            if (!activation.Activated || activation.Session is null)
            {
                return Create();
            }

            session = activation.Session;
            attached = session.AttachedToExisting;
            owned = session.OwnsTarget;
            finalStage = MatrixAttemptStage.Evaluation;
            evaluationRunId = Identity(
                matrixRunId,
                application.ApplicationAlias,
                warmup ? "warmup" : "measured",
                number,
                plan.SourceCommitSha);
            session.TargetBinding.Validate();
            var evaluated = await evaluator(
                recipe,
                session.TargetBinding,
                evaluationRunId,
                deadline.Token).ConfigureAwait(false);
            session.TargetBinding.Validate();
            if (evaluated.Application.CollectionStatus
                != EvaluationCollectionStatus.Evaluated)
            {
                failures.Add(MapLimitation(evaluated.Application.Limitations));
                status = MatrixAttemptStatus.Blocked;
                scorecard = null;
                recommendation = null;
                evaluationRunId = null;
            }
            else
            {
                scorecard = evaluated.Application;
                recommendation = evaluated.Recommendation;
                status = MatrixAttemptStatus.Evaluated;
                finalStage = MatrixAttemptStage.Completed;
            }
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            failures.Add(finalStage < MatrixAttemptStage.Evaluation
                ? MatrixFailureCode.ActivationTimedOut
                : MatrixFailureCode.EvaluationTimedOut);
            status = MatrixAttemptStatus.Failed;
        }
        catch (EvaluationContractException)
        {
            failures.Add(MatrixFailureCode.EvaluationFailed);
            status = MatrixAttemptStatus.Failed;
            scorecard = null;
            recommendation = null;
            evaluationRunId = null;
        }
        catch (MatrixContractException)
        {
            failures.Add(MatrixFailureCode.EvaluationFailed);
            status = MatrixAttemptStatus.Failed;
            scorecard = null;
            recommendation = null;
            evaluationRunId = null;
        }
        finally
        {
            if (session is not null)
            {
                finalStage = status == MatrixAttemptStatus.Evaluated
                    ? MatrixAttemptStage.Completed
                    : MatrixAttemptStage.Cleanup;
                cleanupSucceeded = await session.CleanupAsync()
                    .ConfigureAwait(false);
                if (!cleanupSucceeded)
                {
                    failures.Add(MatrixFailureCode.CleanupFailed);
                }
            }
        }
        return Create();

        MatrixAttemptRecord Create()
        {
            timer.Stop();
            var duration = checked((int)Math.Min(
                timer.ElapsedMilliseconds,
                AgentAccessMatrixVersion.MaximumDurationMs));
            return new MatrixAttemptRecord(
                AgentAccessMatrixVersion.Schema,
                matrixRunId,
                Identity(
                    matrixRunId,
                    application.ApplicationAlias,
                    warmup ? "warmup" : "measured",
                    number),
                recipe.RecipeId,
                application.ApplicationAlias,
                number,
                warmup,
                status,
                finalStage,
                startedAtUtc,
                DateTimeOffset.UtcNow,
                attached,
                owned,
                cleanupSucceeded,
                evaluationRunId,
                scorecard,
                recommendation,
                failures.Order().ToArray(),
                duration);
        }
    }

    private static string Identity(params object[] values)
    {
        var identity = string.Join('|', values);
        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            .ToLowerInvariant();
    }

    private static MatrixFailureCode MapLimitation(
        IReadOnlyList<EvaluationLimitationCode> limitations)
    {
        if (limitations.Contains(EvaluationLimitationCode.WindowAmbiguous))
            return MatrixFailureCode.WindowAmbiguous;
        if (limitations.Contains(EvaluationLimitationCode.WindowUnavailable))
            return MatrixFailureCode.WindowUnavailable;
        if (limitations.Contains(EvaluationLimitationCode.ApplicationUnavailable))
            return MatrixFailureCode.ApplicationUnavailable;
        if (limitations.Contains(
                EvaluationLimitationCode.ApplicationIdentityUnavailable))
            return MatrixFailureCode.ApplicationIdentityUnavailable;
        if (limitations.Contains(EvaluationLimitationCode.CaptureTimedOut))
            return MatrixFailureCode.EvaluationTimedOut;
        if (limitations.Contains(EvaluationLimitationCode.EnvironmentBlocked))
            return MatrixFailureCode.EnvironmentBlocked;
        return MatrixFailureCode.EvaluationFailed;
    }

    private static MatrixContractException Failure(string code) => new(
        code,
        "The matrix run binding is invalid.");
}

internal delegate Task<MatrixAttemptEvaluation> MatrixAttemptEvaluator(
    MatrixApplicationRecipe recipe,
    ExactTargetBinding targetBinding,
    string evaluationRunId,
    CancellationToken cancellationToken);

public sealed record MatrixAttemptEvaluation(
    ApplicationScorecard Application,
    AdapterRecommendation Recommendation);

public sealed record MatrixRunResult(
    IReadOnlyList<MatrixAttemptRecord> Attempts,
    MatrixRunSummary Summary);
