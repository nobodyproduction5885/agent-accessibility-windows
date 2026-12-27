using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix;

public static class MatrixReportValidator
{
    public static void ValidateSummary(
        MatrixRunSummary summary,
        MatrixPlan plan,
        MatrixSufficiencyProfile sufficiencyProfile,
        EvaluationWeightProfile evaluationProfile,
        IReadOnlyList<MatrixApplicationRecipe> recipes,
        IReadOnlyList<MatrixAttemptRecord> attempts)
    {
        var expected = MatrixSufficiencyEvaluator.Summarize(
            summary.MatrixRunId,
            plan,
            sufficiencyProfile,
            evaluationProfile,
            recipes,
            attempts);
        if (!Equivalent(expected, summary))
        {
            throw Failure("MATRIX_SUMMARY_RECOMPUTATION_INVALID");
        }
    }

    public static void ValidateComparison(
        MatrixComparison comparison,
        MatrixRunSummary baseline,
        MatrixRunSummary candidate,
        MatrixSufficiencyProfile sufficiencyProfile,
        EvaluationWeightProfile evaluationProfile)
    {
        var expected = MatrixSummaryComparer.Compare(
            baseline,
            candidate,
            sufficiencyProfile,
            evaluationProfile);
        if (!Equivalent(expected, comparison))
        {
            throw Failure("MATRIX_COMPARISON_RECOMPUTATION_INVALID");
        }
    }

    private static bool Equivalent<T>(T expected, T actual) =>
        EvaluationJson.Serialize(expected).AsSpan().SequenceEqual(
            EvaluationJson.Serialize(actual));

    private static MatrixContractException Failure(string code) => new(
        code,
        "The matrix report does not match its validated attempts.");
}
