using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix;

public static class MatrixRetryPolicy
{
    // MeasuredAttempts initial samples, followed by FIFO replacement slots only for
    // pre-evaluation activation failures whose cleanup completed. Warmups never retry.
    // Evaluation/unknown outcomes are never retried with a new action identity.
    public static bool ShouldRunNext(MatrixApplicationPlan application, IReadOnlyList<MatrixAttemptRecord> measured)
    {
        if (measured.Count >= application.MaximumAttempts) return false;
        if (measured.Count < application.MeasuredAttempts) return true;
        var replacements = measured.Count - application.MeasuredAttempts;
        return measured.Count(IsRetryable) > replacements;
    }

    public static bool IsRetryable(MatrixAttemptRecord attempt) => !attempt.Warmup
        && attempt.Status is MatrixAttemptStatus.Blocked or MatrixAttemptStatus.Failed
        && attempt.FinalStage < MatrixAttemptStage.Evaluation
        && !attempt.AttachedToExisting && !attempt.OwnedTarget && attempt.CleanupSucceeded
        && attempt.EvaluationRunId is null && attempt.Application is null && attempt.Recommendation is null
        && attempt.Failures.Count == 1
        && attempt.Failures[0] is MatrixFailureCode.ActivationFailed or MatrixFailureCode.ActivationTimedOut;

    public static void ValidateHistory(MatrixApplicationPlan application, IReadOnlyList<MatrixAttemptRecord> measured)
    {
        for (var index = 0; index < measured.Count; index++)
        {
            if (!ShouldRunNext(application, measured.Take(index).ToArray()))
                throw new MatrixContractException("MATRIX_RETRY_HISTORY_INVALID", "The matrix retry history exceeds its deterministic policy.");
        }
    }
}
