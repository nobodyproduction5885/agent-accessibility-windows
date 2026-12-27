using System.Text;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix;

public static class MatrixReportFormatter
{
    public static string ToMarkdown(MatrixRunSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var builder = new StringBuilder();
        builder.AppendLine("# AgentAccess private application matrix");
        builder.AppendLine();
        builder.AppendLine($"- Matrix run: `{summary.MatrixRunId}`");
        builder.AppendLine($"- Plan: `{summary.MatrixPlanId}`");
        builder.AppendLine($"- Sufficiency profile: `{summary.SufficiencyProfileId}`");
        builder.AppendLine($"- Plan content: `{summary.MatrixPlanHash}`");
        builder.AppendLine($"- Profile content: `{summary.SufficiencyProfileHash}`");
        builder.AppendLine($"- Attempt set: `{summary.AttemptSetHash}`");
        builder.AppendLine();
        builder.AppendLine("| Alias | Warmup | Measured | Evaluated | Sufficiency | Decision |");
        builder.AppendLine("| --- | ---: | ---: | ---: | --- | --- |");
        foreach (var application in summary.Applications)
        {
            builder.AppendLine(
                $"| `{application.ApplicationAlias}` | "
                + $"{application.WarmupAttempts} | "
                + $"{application.MeasuredAttempts} | "
                + $"{application.EvaluatedAttempts} | "
                + $"{application.Sufficiency} | "
                + $"{application.Decision.Kind} |");
        }
        return builder.ToString();
    }

    public static string ToMarkdown(MatrixComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        var builder = new StringBuilder();
        builder.AppendLine("# AgentAccess private matrix comparison");
        builder.AppendLine();
        builder.AppendLine($"- Classification: `{comparison.Classification}`");
        builder.AppendLine($"- Baseline: `{comparison.BaselineMatrixRunId}`");
        builder.AppendLine($"- Candidate: `{comparison.CandidateMatrixRunId}`");
        builder.AppendLine();
        builder.AppendLine("| Alias | Classification | Score delta | Coverage delta | Confidence delta |");
        builder.AppendLine("| --- | --- | ---: | ---: | ---: |");
        foreach (var application in comparison.Applications)
        {
            builder.AppendLine(
                $"| `{application.ApplicationAlias}` | "
                + $"{application.Classification} | "
                + $"{application.MedianScoreDelta?.ToString() ?? "NE"} | "
                + $"{application.MedianCoverageDelta} | "
                + $"{application.MinimumConfidenceDelta} |");
        }
        foreach (var application in comparison.Applications)
        {
            builder.AppendLine();
            builder.AppendLine($"## `{application.ApplicationAlias}` dimensions and findings");
            builder.AppendLine();
            builder.AppendLine("| Dimension | Classification | Score delta | Range delta | Coverage delta | Confidence delta |");
            builder.AppendLine("| --- | --- | ---: | ---: | ---: | ---: |");
            foreach (var dimension in application.Dimensions)
                builder.AppendLine($"| {dimension.Dimension} | {dimension.Classification} | {dimension.MedianScoreDelta?.ToString() ?? "NE"} | "
                    + $"{dimension.ScoreRangeDelta?.ToString() ?? "NE"} | {dimension.MedianCoverageDelta?.ToString() ?? "NE"} | {dimension.MinimumConfidenceDelta?.ToString() ?? "NE"} |");
            builder.AppendLine();
            foreach (var finding in application.NewFindingIdentities)
                builder.AppendLine($"- New: `{finding.Code}` / `{finding.Origin}` / `{finding.MaximumSeverity}`");
            foreach (var finding in application.ResolvedFindingIdentities)
                builder.AppendLine($"- Resolved: `{finding.Code}` / `{finding.Origin}` / `{finding.MaximumSeverity}`");
        }
        return builder.ToString();
    }
}
