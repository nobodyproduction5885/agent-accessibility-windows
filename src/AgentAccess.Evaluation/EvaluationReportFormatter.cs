using System.Text;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation;

public static class EvaluationReportFormatter
{
    public static string ToMarkdown(EvaluationRunReport report)
    {
        EvaluationValidators.ValidateRunReport(report);
        var builder = new StringBuilder();
        builder.AppendLine("# Agent Accessibility Score");
        builder.AppendLine();
        builder.AppendLine($"- Run: `{report.RunId}`");
        builder.AppendLine($"- Source: `{report.SourceCommitSha}`");
        builder.AppendLine($"- Weight profile: `{report.WeightProfileId}`");
        builder.AppendLine($"- Status: `{report.Status}`");
        builder.AppendLine($"- Score: `{Format(report.Score)}`");
        builder.AppendLine($"- Coverage: `{report.Coverage}`");
        builder.AppendLine($"- Confidence: `{report.Confidence}`");
        builder.AppendLine($"- Critical finding: `{report.HasCriticalFinding}`");
        builder.AppendLine();
        builder.AppendLine("## Applications");
        builder.AppendLine();
        builder.AppendLine("| Alias | Version class | Environment class | Score | Coverage | Confidence | Status | Limitations |");
        builder.AppendLine("| --- | --- | --- | ---: | ---: | ---: | --- | --- |");
        foreach (var application in report.Applications)
        {
            builder.AppendLine(
                $"| `{application.ApplicationAlias}` | `{application.ApplicationVersionClass ?? "not-evaluated"}` | `{application.EnvironmentClass ?? "not-evaluated"}` | {Format(application.Score)} | {application.Coverage} | {application.Confidence} | `{application.Status}` | `{FormatLimitations(application.Limitations)}` |");
        }
        builder.AppendLine();
        builder.AppendLine("## Findings");
        builder.AppendLine();
        var findings = report.Applications
            .SelectMany(value => value.Findings)
            .OrderByDescending(value => value.Severity)
            .ThenBy(value => value.ApplicationAlias, StringComparer.Ordinal)
            .ThenBy(value => value.Code)
            .ToArray();
        if (findings.Length == 0)
        {
            builder.AppendLine("No findings.");
        }
        else
        {
            builder.AppendLine("| Application | Scenario | Severity | Origin | Code | Evidence |");
            builder.AppendLine("| --- | --- | --- | --- | --- | ---: |");
            foreach (var finding in findings)
            {
                builder.AppendLine(
                    $"| `{finding.ApplicationAlias}` | `{finding.ScenarioId}` | `{finding.Severity}` | `{finding.Origin}` | `{finding.Code}` | {finding.EvidenceCount}/{finding.EligibleCount} |");
            }
        }
        builder.AppendLine();
        builder.AppendLine("## Adapter recommendations");
        builder.AppendLine();
        foreach (var recommendation in report.Recommendations)
        {
            builder.AppendLine(
                $"- `{recommendation.ApplicationAlias}`: `{recommendation.Kind}` (priority {recommendation.Priority}, owner decision {recommendation.RequiresOwnerDecision.ToString().ToLowerInvariant()})");
        }
        builder.AppendLine();
        builder.AppendLine("This default report contains aliases, counts, scores, stable classifications, and hashes only. It does not contain raw UI text, screenshots, paths, credentials, or local identity.");
        return builder.ToString();
    }

    public static string ToMarkdown(EvaluationComparison comparison)
    {
        EvaluationValidators.ValidateComparison(comparison);
        var builder = new StringBuilder();
        builder.AppendLine("# Agent Accessibility Score comparison");
        builder.AppendLine();
        builder.AppendLine($"- Baseline: `{comparison.BaselineRunId}`");
        builder.AppendLine($"- Candidate: `{comparison.CandidateRunId}`");
        builder.AppendLine($"- Profile: `{comparison.WeightProfileId}`");
        builder.AppendLine($"- Classification: `{comparison.Classification}`");
        builder.AppendLine($"- Score delta: `{Format(comparison.ScoreDelta)}`");
        builder.AppendLine($"- Coverage delta: `{comparison.CoverageDelta}`");
        builder.AppendLine($"- Confidence delta: `{comparison.ConfidenceDelta}`");
        builder.AppendLine();
        builder.AppendLine("| Dimension | Baseline | Candidate | Delta | Classification |");
        builder.AppendLine("| --- | ---: | ---: | ---: | --- |");
        foreach (var dimension in comparison.Dimensions)
        {
            builder.AppendLine(
                $"| `{dimension.Dimension}` | {Format(dimension.BaselineScore)} | {Format(dimension.CandidateScore)} | {Format(dimension.ScoreDelta)} | `{dimension.Classification}` |");
        }
        builder.AppendLine();
        builder.AppendLine($"- New finding IDs: `{comparison.NewFindingIds.Count}`");
        builder.AppendLine($"- Resolved finding IDs: `{comparison.ResolvedFindingIds.Count}`");
        return builder.ToString();
    }

    private static string Format(int? value) => value?.ToString() ?? "not-evaluated";

    private static string FormatLimitations(
        IReadOnlyList<EvaluationLimitationCode> values) =>
        values.Count == 0
            ? "none"
            : string.Join(',', values);
}
