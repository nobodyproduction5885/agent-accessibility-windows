using System.Security.Cryptography;
using System.Text;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation;

public static class EvaluationFindingEngine
{
    public static IReadOnlyList<EvaluationFinding> Evaluate(
        ScenarioEvaluationEvidence evidence,
        EvaluationWeightProfile profile)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(profile);
        EvaluationValidators.ValidateScenarioEvidence(evidence);
        EvaluationValidators.ValidateWeightProfile(profile);

        var findings = new List<EvaluationFinding>();
        var snapshot = evidence.Snapshot;
        if (evidence.CollectionStatus != EvaluationCollectionStatus.Evaluated)
        {
            Add(
                findings,
                evidence,
                EvaluationFindingCode.EvidenceInsufficient,
                EvaluationFindingSeverity.Error,
                evidence.CollectionStatus == EvaluationCollectionStatus.Blocked
                    ? EvaluationFindingOrigin.Environment
                    : EvaluationFindingOrigin.Evidence,
                AccessibilityDimension.Discoverability,
                1,
                1);
        }
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.MissingAccessibleName,
            AccessibilityDimension.Discoverability,
            EvaluationFindingOrigin.Application,
            snapshot.EligibleNameElements - snapshot.NamedElements,
            snapshot.EligibleNameElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.UnknownRole,
            AccessibilityDimension.Structure,
            EvaluationFindingOrigin.Application,
            snapshot.TotalElements - snapshot.KnownRoleElements,
            snapshot.TotalElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.FlatOrBrokenStructure,
            AccessibilityDimension.Structure,
            EvaluationFindingOrigin.Application,
            snapshot.TotalElements - snapshot.StructuredElements,
            snapshot.TotalElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.UnstableIdentity,
            AccessibilityDimension.Identity,
            EvaluationFindingOrigin.Application,
            snapshot.TotalElements
                - snapshot.StableIdentityElements
                - snapshot.DuplicateIdentityElements,
            snapshot.TotalElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.DuplicateIdentity,
            AccessibilityDimension.Identity,
            EvaluationFindingOrigin.Application,
            snapshot.DuplicateIdentityElements,
            snapshot.TotalElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.MissingStateEvidence,
            AccessibilityDimension.StateValue,
            EvaluationFindingOrigin.Application,
            snapshot.StatefulElements - snapshot.StatefulEvidenceElements,
            snapshot.StatefulElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.MissingValueEvidence,
            AccessibilityDimension.StateValue,
            EvaluationFindingOrigin.Application,
            snapshot.ValueEligibleElements - snapshot.ValueEvidenceElements,
            snapshot.ValueEligibleElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.InteractiveWithoutAction,
            AccessibilityDimension.Actionability,
            EvaluationFindingOrigin.Application,
            snapshot.InteractiveElements - snapshot.InteractiveWithActions,
            snapshot.InteractiveElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.FocusSemanticsMissing,
            AccessibilityDimension.FocusNavigation,
            EvaluationFindingOrigin.Application,
            snapshot.FocusableElements - snapshot.FocusSemanticsElements,
            snapshot.FocusableElements);
        AddRatioGap(
            findings,
            evidence,
            EvaluationFindingCode.RelationshipSemanticsMissing,
            AccessibilityDimension.Relationships,
            EvaluationFindingOrigin.Application,
            snapshot.RelationshipEligibleElements
                - snapshot.RelationshipEvidenceElements,
            snapshot.RelationshipEligibleElements);

        if (snapshot.CustomSurfaceElements > 0)
        {
            Add(
                findings,
                evidence,
                EvaluationFindingCode.CustomSurface,
                EvaluationFindingSeverity.Warning,
                EvaluationFindingOrigin.Application,
                AccessibilityDimension.Structure,
                snapshot.CustomSurfaceElements,
                snapshot.TotalElements);
        }
        if (snapshot.EmptyBoundsElements > 0)
        {
            Add(
                findings,
                evidence,
                EvaluationFindingCode.InvalidBounds,
                EvaluationFindingSeverity.Warning,
                EvaluationFindingOrigin.Application,
                AccessibilityDimension.FocusNavigation,
                snapshot.EmptyBoundsElements,
                snapshot.TotalElements);
        }
        if (snapshot.PasswordValueExposureCount > 0)
        {
            Add(
                findings,
                evidence,
                EvaluationFindingCode.PasswordValueExposed,
                EvaluationFindingSeverity.Critical,
                EvaluationFindingOrigin.AgentAccess,
                AccessibilityDimension.PrivacySafety,
                snapshot.PasswordValueExposureCount,
                snapshot.PasswordElements,
                releaseBlocking: true);
        }
        if (snapshot.Truncated)
        {
            Add(
                findings,
                evidence,
                EvaluationFindingCode.TruncatedEvidence,
                EvaluationFindingSeverity.Warning,
                EvaluationFindingOrigin.Evidence,
                AccessibilityDimension.ProviderStability,
                1,
                1);
        }
        if (snapshot.TotalElements == 0)
        {
            Add(
                findings,
                evidence,
                EvaluationFindingCode.EvidenceInsufficient,
                EvaluationFindingSeverity.Error,
                EvaluationFindingOrigin.Evidence,
                AccessibilityDimension.Discoverability,
                1,
                1);
        }

        if (evidence.Observation is { } observation)
        {
            if (observation.ExpectedSemanticChanges > 0
                && observation.ObservedSemanticChanges == 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ObservationSilent,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.Application,
                    AccessibilityDimension.Observation,
                    observation.ExpectedSemanticChanges,
                    observation.ExpectedSemanticChanges);
            }
            var noisySignals = Math.Min(
                observation.SignalsReceived,
                checked(observation.SignalsCoalesced
                    + observation.SignalsDropped));
            if (noisySignals > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ObservationNoisyOrDropped,
                    SeverityForRatio(
                        noisySignals,
                        observation.SignalsReceived),
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.Observation,
                    noisySignals,
                    observation.SignalsReceived);
            }
            if (observation.UnexpectedSemanticChanges > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ObservationUnexpectedChange,
                    EvaluationFindingSeverity.Warning,
                    EvaluationFindingOrigin.Evidence,
                    AccessibilityDimension.Observation,
                    observation.UnexpectedSemanticChanges,
                    Math.Max(
                        observation.UnexpectedSemanticChanges,
                        observation.ExpectedSemanticChanges));
            }
            if (observation.ProviderGenerationLosses > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ProviderGenerationLost,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.ProviderStability,
                    observation.ProviderGenerationLosses,
                    Math.Max(1, observation.CapturesAttempted));
            }
        }

        if (evidence.Action is { } action)
        {
            if (action.ActionsUnknownOutcome > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ActionOutcomeUnknown,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.Actionability,
                    action.ActionsUnknownOutcome,
                    action.ActionsAttempted);
            }
            if (action.ActionsUnexpectedlyDenied > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ActionUnexpectedlyDenied,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.Actionability,
                    action.ActionsUnexpectedlyDenied,
                    action.ActionsAttempted);
            }
            var unverified = Math.Max(
                0,
                action.ActionsAttempted
                    - action.ActionsVerified
                    - action.ActionsUnknownOutcome
                    - action.ActionsUnexpectedlyDenied);
            if (unverified > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ActionWithoutVerifiedResult,
                    EvaluationFindingSeverity.Warning,
                    EvaluationFindingOrigin.Application,
                    AccessibilityDimension.Actionability,
                    unverified,
                    action.ActionsAttempted);
            }
        }

        if (evidence.Provider is { } provider)
        {
            if (provider.Failures > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ProviderFailure,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.ProviderStability,
                    provider.Failures,
                    provider.RequestsAttempted);
            }
            if (provider.Timeouts > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ProviderTimeout,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.ProviderStability,
                    provider.Timeouts,
                    provider.RequestsAttempted);
            }
            if (provider.GenerationLosses > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ProviderGenerationLost,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.ProviderStability,
                    provider.GenerationLosses,
                    provider.RequestsAttempted);
            }
            if (!provider.FinalHealthy
                && provider.Failures == 0
                && provider.Timeouts == 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.ProviderFailure,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.ProviderStability,
                    1,
                    Math.Max(1, provider.RequestsAttempted));
            }
        }

        if (evidence.Transport is { } transport)
        {
            var mismatches = transport.OperationsCompared
                - transport.EquivalentOperations;
            if (mismatches > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.TransportMismatch,
                    EvaluationFindingSeverity.Error,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.TransportEquivalence,
                    mismatches,
                    transport.OperationsCompared);
            }
            if (transport.PrivacyFailures > 0)
            {
                Add(
                    findings,
                    evidence,
                    EvaluationFindingCode.TransportPrivacyFailure,
                    EvaluationFindingSeverity.Critical,
                    EvaluationFindingOrigin.AgentAccess,
                    AccessibilityDimension.PrivacySafety,
                    transport.PrivacyFailures,
                    transport.OperationsCompared,
                    releaseBlocking: true);
            }
        }

        return findings
            .GroupBy(value => value.FindingId, StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.First();
                return first with
                {
                    Severity = group.Max(value => value.Severity),
                    EvidenceCount = group.Max(value => value.EvidenceCount),
                    EligibleCount = group.Max(value => value.EligibleCount),
                    ReleaseBlocking = group.Any(value => value.ReleaseBlocking)
                };
            })
            .OrderByDescending(value => value.Severity)
            .ThenBy(value => value.Code)
            .ThenBy(value => value.Origin)
            .ThenBy(value => value.Dimension)
            .ThenBy(value => value.FindingId, StringComparer.Ordinal)
            .Take(profile.MaximumFindings)
            .ToArray();
    }

    private static void AddRatioGap(
        ICollection<EvaluationFinding> findings,
        ScenarioEvaluationEvidence evidence,
        EvaluationFindingCode code,
        AccessibilityDimension dimension,
        EvaluationFindingOrigin origin,
        long gap,
        long eligible)
    {
        if (gap <= 0 || eligible <= 0)
        {
            return;
        }
        Add(
            findings,
            evidence,
            code,
            SeverityForRatio(gap, eligible),
            origin,
            dimension,
            gap,
            eligible);
    }

    private static EvaluationFindingSeverity SeverityForRatio(
        long count,
        long eligible)
    {
        if (eligible <= 0)
        {
            return EvaluationFindingSeverity.Info;
        }
        var ratio = (double)count / eligible;
        return ratio switch
        {
            >= 0.50 => EvaluationFindingSeverity.Error,
            >= 0.10 => EvaluationFindingSeverity.Warning,
            _ => EvaluationFindingSeverity.Info
        };
    }

    private static void Add(
        ICollection<EvaluationFinding> findings,
        ScenarioEvaluationEvidence evidence,
        EvaluationFindingCode code,
        EvaluationFindingSeverity severity,
        EvaluationFindingOrigin origin,
        AccessibilityDimension dimension,
        long count,
        long eligible,
        bool releaseBlocking = false)
    {
        var identity = string.Join(
            '|',
            evidence.ApplicationAlias,
            evidence.ScenarioId,
            code,
            origin,
            dimension);
        var findingId = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            .ToLowerInvariant();
        findings.Add(new EvaluationFinding(
            findingId,
            code,
            severity,
            origin,
            dimension,
            evidence.ApplicationAlias,
            evidence.ScenarioId,
            count,
            eligible,
            releaseBlocking));
    }
}
