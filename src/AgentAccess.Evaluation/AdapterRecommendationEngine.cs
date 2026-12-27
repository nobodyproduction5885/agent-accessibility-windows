using System.Security.Cryptography;
using System.Text;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation;

public static class AdapterRecommendationEngine
{
    public static AdapterRecommendation Recommend(
        ApplicationScorecard scorecard,
        IReadOnlyList<ScenarioEvaluationEvidence> evidence)
    {
        ArgumentNullException.ThrowIfNull(scorecard);
        ArgumentNullException.ThrowIfNull(evidence);
        var applicationEvidence = evidence
            .Where(value => string.Equals(
                value.ApplicationAlias,
                scorecard.ApplicationAlias,
                StringComparison.Ordinal))
            .ToArray();
        var findingCodes = scorecard.Findings
            .Select(value => value.Code)
            .Distinct()
            .Order()
            .ToArray();

        AdapterRecommendationKind kind;
        int priority;
        int? expectedImpact;
        var requiresOwnerDecision = false;

        if (scorecard.Findings.Any(value =>
                value.Origin == EvaluationFindingOrigin.AgentAccess
                && value.Severity >= EvaluationFindingSeverity.Error))
        {
            kind = AdapterRecommendationKind.AgentAccessCorrection;
            priority = 100;
            expectedImpact = scorecard.Score is null
                ? null
                : Math.Min(30, 100 - scorecard.Score.Value);
        }
        else if (scorecard.Findings.Any(value =>
            value.Code == EvaluationFindingCode.SemanticAdapterExhausted
            && value.Origin == EvaluationFindingOrigin.Evidence
            && value.Severity >= EvaluationFindingSeverity.Error))
        {
            kind = AdapterRecommendationKind.FallbackPerceptionCandidate;
            priority = 90;
            expectedImpact = null;
            requiresOwnerDecision = true;
        }
        else if (scorecard.Score is null)
        {
            kind = AdapterRecommendationKind.InsufficientEvidence;
            priority = 80;
            expectedImpact = null;
        }
        else
        {
            var customSurfaces = applicationEvidence.Sum(value =>
                (long)value.Snapshot.CustomSurfaceElements);
            var legacySignals = applicationEvidence.Sum(value =>
                (long)value.Snapshot.LegacyAccessibilitySignalElements);
            var totalElements = applicationEvidence.Sum(value =>
                (long)value.Snapshot.TotalElements);
            var applicationErrors = scorecard.Findings.Any(value =>
                value.Origin == EvaluationFindingOrigin.Application
                && value.Severity >= EvaluationFindingSeverity.Error);

            if (customSurfaces > 0 && legacySignals > 0)
            {
                kind = AdapterRecommendationKind.LegacyAccessibilityAdapter;
                priority = 75;
                expectedImpact = Math.Min(35, 100 - scorecard.Score.Value);
            }
            else if (customSurfaces > 0 && totalElements <= customSurfaces + 1)
            {
                kind = AdapterRecommendationKind.UnsupportedSurface;
                priority = 85;
                expectedImpact = Math.Min(50, 100 - scorecard.Score.Value);
            }
            else if (customSurfaces > 0 || applicationErrors)
            {
                kind = AdapterRecommendationKind.ApplicationSemanticAdapter;
                priority = 70;
                expectedImpact = Math.Min(30, 100 - scorecard.Score.Value);
            }
            else
            {
                kind = AdapterRecommendationKind.None;
                priority = scorecard.Score.Value >= 85 ? 0 : 30;
                expectedImpact = null;
            }
        }

        var identity = string.Join(
            '|',
            scorecard.ApplicationAlias,
            kind,
            string.Join(',', findingCodes));
        var recommendationId = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            .ToLowerInvariant();
        return new AdapterRecommendation(
            recommendationId,
            scorecard.ApplicationAlias,
            kind,
            priority,
            expectedImpact,
            requiresOwnerDecision,
            findingCodes);
    }
}
