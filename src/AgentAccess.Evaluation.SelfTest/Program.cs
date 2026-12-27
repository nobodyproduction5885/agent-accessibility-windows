using System.Text;
using System.Security.Cryptography;
using AgentAccess.Core;
using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;

var tests = new List<TestCase>
{
    new("strict JSON rejects unknown members", StrictJsonRejectsUnknownMembers),
    new("strict JSON rejects duplicate members", StrictJsonRejectsDuplicateMembers),
    new("strict JSON rejects numeric enums", StrictJsonRejectsNumericEnums),
    new("plan rejects path-bearing aliases", PlanRejectsPathBearingAliases),
    new("default weights are complete and total one hundred", DefaultWeightsAreComplete),
    new("weight profile rejects duplicate dimensions", WeightProfileRejectsDuplicates),
    new("read-only scenario rejects attempted actions", ReadOnlyRejectsActions),
    new("noninteractive elements are not penalized for actions", NoninteractiveNotPenalized),
    new("missing evidence is not converted to zero score", MissingEvidenceIsNotZero),
    new("perfect semantic evidence scores one hundred", PerfectEvidenceScoresOneHundred),
    new("password value exposure blocks independently of score", PasswordExposureBlocks),
    new("truncation lowers confidence", TruncationLowersConfidence),
    new("missing names produce application findings", MissingNamesProduceFinding),
    new("custom surfaces recommend semantic adapters", CustomSurfaceRecommendsAdapter),
    new("legacy signals recommend legacy adapter", LegacySignalRecommendsAdapter),
    new("AgentAccess failures recommend product correction", ProductFailureRecommendsCorrection),
    new("insufficient coverage recommends more evidence", InsufficientCoverageRecommendation),
    new("fallback perception is never inferred from custom surface", FallbackIsNotAutomatic),
    new("comparison detects regression", ComparisonDetectsRegression),
    new("comparison detects improvement", ComparisonDetectsImprovement),
    new("comparison rejects incompatible profiles", ComparisonRejectsProfiles),
    new("comparison rejects incompatible application fingerprints", ComparisonRejectsFingerprints),
    new("snapshot extraction detects duplicate identity and password exposure", SnapshotExtractionDetectsSafety),
    new("observation extraction preserves bounded metrics", ObservationExtractionPreservesMetrics),
    new("finding identities are deterministic", FindingIdsAreDeterministic),
    new("transport mismatch is classified as AgentAccess defect", TransportMismatchIsProductDefect),
    new("run groups scenarios by application alias", RunGroupsApplications),
    new("Markdown report contains no raw UI text", MarkdownReportIsPrivacySafe),
    new("run rejects weight profile mismatch", RunRejectsWeightProfileMismatch),
    new("run rejects conflicting fingerprints for one alias", RunRejectsConflictingFingerprints),
    new("mixed null and nonnull fingerprints preserve the known identity", MixedFingerprintsPreserveKnownIdentity),
    new("blocked collection cannot smuggle semantic evidence", BlockedCollectionRejectsEvidence),
    new("blocked collection remains blocked and unscored", BlockedCollectionRemainsBlocked),
    new("duplicate identities produce a distinct finding", DuplicateIdentitiesProduceFinding),
    new("relationship extraction counts only eligible elements", RelationshipExtractionCountsEligibleOnly),
    new("coalesced and unexpected observations remain explicit", ObservationNoiseRemainsExplicit),
    new("unknown and denied actions retain AgentAccess origin", ActionFailuresRetainOrigin),
    new("transport privacy failure is independently critical", TransportPrivacyFailureBlocks),
    new("deep report validation rejects duplicate dimensions", ReportRejectsDuplicateDimensions),
    new("deep report validation rejects duplicate findings", ReportRejectsDuplicateFindings),
    new("report serialization round trip remains deeply valid", ReportRoundTripIsValid),
    new("maximum bounded evidence is accepted and overflow is rejected", MaximumEvidenceBoundsAreSafe),
    new("midpoint rounding is away from zero", MidpointRoundingIsAwayFromZero),
    new("low coverage with high measured score is withheld", LowCoverageHighScoreIsWithheld),
    new("high coverage critical evidence keeps score but blocks", HighCoverageCriticalKeepsScore),
    new("provider instability lowers confidence", ProviderInstabilityLowersConfidence),
    new("comparison movement below threshold is unchanged", ComparisonBelowThresholdIsUnchanged),
    new("new critical finding overrides score movement", NewCriticalFindingOverridesImprovement),
    new("comparison preserves new and resolved finding identities", ComparisonPreservesFindingIdentities),
    new("one fingerprint conflict makes the run pair not comparable", AnyFingerprintConflictIsNotComparable),
    new("application aggregation preserves unevaluated dimensions", ApplicationAggregationPreservesUnevaluated),
    new("report ordering is deterministic", ReportOrderingIsDeterministic),
    new("fallback recommendation requires explicit reviewed evidence", FallbackRequiresExplicitEvidence),
    new("legacy signals take precedence over unsupported classification", LegacySignalsTakePrecedence),
    new("zero eligible units remain not evaluated", ZeroEligibleUnitsRemainNotEvaluated),
    new("comparison rejects application set drift", ComparisonRejectsApplicationSetDrift),
    new("comparison rejects unproven fingerprints", ComparisonRejectsUnprovenFingerprints),
    new("profile validation rejects tampered application aggregate", ProfileValidationRejectsTamperedApplicationAggregate),
    new("profile validation rejects tampered report aggregate", ProfileValidationRejectsTamperedReportAggregate),
    new("profile validation rejects recommendation finding drift", ProfileValidationRejectsRecommendationFindingDrift)
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine("PASS " + test.Name);
    }
    catch (Exception ex)
    {
        failures.Add(test.Name + ": " + ex.Message);
        Console.Error.WriteLine("FAIL " + test.Name + ": " + ex.Message);
    }
}

Console.WriteLine($"Evaluation self-tests: {tests.Count - failures.Count}/{tests.Count} passed");
return failures.Count == 0 ? 0 : 1;

static Task StrictJsonRejectsUnknownMembers()
{
    var json = EvaluationJson.Serialize(DefaultPlan());
    var text = Encoding.UTF8.GetString(json);
    var invalid = Encoding.UTF8.GetBytes(text[..^1] + ",\"unexpected\":true}");
    Assert.Code(
        "EVALUATION_JSON_INVALID",
        () => EvaluationJson.Deserialize<EvaluationPlan>(invalid));
    return Task.CompletedTask;
}

static Task StrictJsonRejectsDuplicateMembers()
{
    var json = Encoding.UTF8.GetBytes(
        "{\"schemaVersion\":\"1.1\",\"schemaVersion\":\"1.1\",\"planId\":\"plan\",\"weightProfileId\":\"agentaccess-semantic-score-1\",\"sourceCommitSha\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"createdAtUtc\":\"2026-08-28T00:00:00Z\",\"privacy\":{\"includeBoundedNonPasswordNames\":false,\"includeBoundedNonPasswordValues\":false,\"maximumTextLength\":0},\"scenarios\":[]}");
    Assert.Code(
        "EVALUATION_JSON_INVALID",
        () => EvaluationJson.Deserialize<EvaluationPlan>(json));
    return Task.CompletedTask;
}

static Task StrictJsonRejectsNumericEnums()
{
    var scenario = PerfectScenario();
    var json = Encoding.UTF8.GetString(EvaluationJson.Serialize(scenario));
    var invalid = Encoding.UTF8.GetBytes(json.Replace(
        "\"mutationPolicy\":\"sampleTargetOnly\"",
        "\"mutationPolicy\":1",
        StringComparison.Ordinal));
    Assert.Code(
        "EVALUATION_JSON_INVALID",
        () => EvaluationJson.Deserialize<ScenarioEvaluationEvidence>(invalid));
    return Task.CompletedTask;
}

static Task PlanRejectsPathBearingAliases()
{
    var plan = DefaultPlan() with
    {
        Scenarios =
        [
            DefaultPlan().Scenarios[0] with
            {
                ApplicationAlias = "C:\\private\\app.exe"
            }
        ]
    };
    Assert.Code("EVALUATION_SCENARIO_PLAN_INVALID", () =>
        EvaluationValidators.ValidatePlan(plan));
    return Task.CompletedTask;
}

static Task DefaultWeightsAreComplete()
{
    var profile = DefaultEvaluationWeights.Create();
    EvaluationValidators.ValidateWeightProfile(profile);
    Assert.Equal(100, profile.Dimensions.Sum(value => value.Weight));
    Assert.Equal(
        Enum.GetValues<AccessibilityDimension>().Length,
        profile.Dimensions.Count);
    return Task.CompletedTask;
}

static Task WeightProfileRejectsDuplicates()
{
    var profile = DefaultEvaluationWeights.Create();
    var invalid = profile with
    {
        Dimensions = profile.Dimensions
            .Take(profile.Dimensions.Count - 1)
            .Append(profile.Dimensions[0])
            .ToArray()
    };
    Assert.Code("EVALUATION_WEIGHT_PROFILE_INVALID", () =>
        EvaluationValidators.ValidateWeightProfile(invalid));
    return Task.CompletedTask;
}

static Task ReadOnlyRejectsActions()
{
    var scenario = PerfectScenario() with
    {
        MutationPolicy = ScenarioMutationPolicy.ReadOnly
    };
    Assert.Code("EVALUATION_READ_ONLY_MUTATION_REJECTED", () =>
        EvaluationValidators.ValidateScenarioEvidence(scenario));
    return Task.CompletedTask;
}

static Task NoninteractiveNotPenalized()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with
        {
            InteractiveElements = 0,
            InteractiveWithActions = 0
        },
        Action = null
    };
    var score = AccessibilityScorer.ScoreScenario(
        scenario,
        DefaultEvaluationWeights.Create());
    var action = score.Dimensions.Single(value =>
        value.Dimension == AccessibilityDimension.Actionability);
    Assert.Equal(EvaluationStatus.NotEvaluated, action.Status);
    Assert.Equal<int?>(null, action.Score);
    return Task.CompletedTask;
}

static Task MissingEvidenceIsNotZero()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = EmptySnapshot(),
        Observation = null,
        Action = null,
        Provider = null,
        Transport = null
    };
    var score = AccessibilityScorer.ScoreScenario(
        scenario,
        DefaultEvaluationWeights.Create());
    Assert.Equal<int?>(null, score.Score);
    Assert.True(score.Findings.Any(value =>
        value.Code == EvaluationFindingCode.EvidenceInsufficient));
    return Task.CompletedTask;
}

static Task PerfectEvidenceScoresOneHundred()
{
    var report = Score(PerfectScenario());
    Assert.Equal(100, report.Score);
    Assert.False(report.HasCriticalFinding);
    Assert.Equal(EvaluationStatus.Evaluated, report.Status);
    return Task.CompletedTask;
}

static Task PasswordExposureBlocks()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with
        {
            PasswordValueExposureCount = 1
        }
    };
    var report = Score(scenario);
    Assert.Equal(EvaluationStatus.Blocked, report.Status);
    Assert.True(report.HasCriticalFinding);
    Assert.True(report.Applications.Single().Findings.Any(value =>
        value.Code == EvaluationFindingCode.PasswordValueExposed
        && value.ReleaseBlocking));
    return Task.CompletedTask;
}

static Task TruncationLowersConfidence()
{
    var profile = DefaultEvaluationWeights.Create();
    var perfect = AccessibilityScorer.ScoreScenario(PerfectScenario(), profile);
    var truncated = AccessibilityScorer.ScoreScenario(
        PerfectScenario() with
        {
            Snapshot = PerfectScenario().Snapshot with { Truncated = true }
        },
        profile);
    Assert.True(truncated.Confidence < perfect.Confidence);
    return Task.CompletedTask;
}

static Task MissingNamesProduceFinding()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { NamedElements = 30 }
    };
    var findings = EvaluationFindingEngine.Evaluate(
        scenario,
        DefaultEvaluationWeights.Create());
    Assert.True(findings.Any(value =>
        value.Code == EvaluationFindingCode.MissingAccessibleName
        && value.Origin == EvaluationFindingOrigin.Application));
    return Task.CompletedTask;
}

static Task CustomSurfaceRecommendsAdapter()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { CustomSurfaceElements = 10 }
    };
    var report = Score(scenario);
    Assert.Equal(
        AdapterRecommendationKind.ApplicationSemanticAdapter,
        report.Recommendations.Single().Kind);
    return Task.CompletedTask;
}

static Task LegacySignalRecommendsAdapter()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with
        {
            CustomSurfaceElements = 10,
            LegacyAccessibilitySignalElements = 10
        }
    };
    var report = Score(scenario);
    Assert.Equal(
        AdapterRecommendationKind.LegacyAccessibilityAdapter,
        report.Recommendations.Single().Kind);
    return Task.CompletedTask;
}

static Task ProductFailureRecommendsCorrection()
{
    var scenario = PerfectScenario() with
    {
        Provider = PerfectScenario().Provider! with { Failures = 1 }
    };
    var report = Score(scenario);
    Assert.Equal(
        AdapterRecommendationKind.AgentAccessCorrection,
        report.Recommendations.Single().Kind);
    return Task.CompletedTask;
}

static Task InsufficientCoverageRecommendation()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = EmptySnapshot(),
        Observation = null,
        Action = null,
        Provider = null,
        Transport = null
    };
    var report = Score(scenario);
    Assert.Equal(
        AdapterRecommendationKind.InsufficientEvidence,
        report.Recommendations.Single().Kind);
    return Task.CompletedTask;
}

static Task FallbackIsNotAutomatic()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { CustomSurfaceElements = 99 }
    };
    var report = Score(scenario);
    Assert.False(report.Recommendations.Any(value =>
        value.Kind == AdapterRecommendationKind.FallbackPerceptionCandidate));
    return Task.CompletedTask;
}

static Task ComparisonDetectsRegression()
{
    var baseline = Score(PerfectScenario(), "baseline");
    var candidate = Score(
        PerfectScenario() with
        {
            Snapshot = PerfectScenario().Snapshot with { NamedElements = 10 }
        },
        "candidate");
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Regression, comparison.Classification);
    return Task.CompletedTask;
}

static Task ComparisonDetectsImprovement()
{
    var baseline = Score(
        PerfectScenario() with
        {
            Snapshot = PerfectScenario().Snapshot with { NamedElements = 10 }
        },
        "baseline");
    var candidate = Score(PerfectScenario(), "candidate");
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Improvement, comparison.Classification);
    return Task.CompletedTask;
}

static Task ComparisonRejectsProfiles()
{
    var baseline = Score(PerfectScenario(), "baseline");
    var candidateSource = Score(PerfectScenario(), "candidate");
    var candidate = candidateSource with
    {
        WeightProfileId = "different-profile",
        Scenarios = candidateSource.Scenarios
            .Select(value => value with { WeightProfileId = "different-profile" })
            .ToArray(),
        Applications = candidateSource.Applications
            .Select(value => value with { WeightProfileId = "different-profile" })
            .ToArray()
    };
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.NotComparable, comparison.Classification);
    return Task.CompletedTask;
}

static Task ComparisonRejectsFingerprints()
{
    var baseline = Score(PerfectScenario() with
    {
        ApplicationFingerprint = new string('a', 64)
    }, "baseline");
    var candidate = Score(PerfectScenario() with
    {
        ApplicationFingerprint = new string('b', 64)
    }, "candidate");
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.NotComparable, comparison.Classification);
    return Task.CompletedTask;
}

static Task ComparisonRejectsApplicationSetDrift()
{
    var baseline = Score(PerfectScenario(), "baseline");
    var candidate = AccessibilityScorer.ScoreRun(
        Run("candidate", [
            PerfectScenario("sample", "scenario-one"),
            PerfectScenario("added", "scenario-two")]),
        DefaultEvaluationWeights.Create());
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.NotComparable, comparison.Classification);
    return Task.CompletedTask;
}

static Task ComparisonRejectsUnprovenFingerprints()
{
    var baseline = Score(PerfectScenario() with
    {
        ApplicationFingerprint = null
    }, "baseline");
    var candidate = Score(PerfectScenario() with
    {
        ApplicationFingerprint = null
    }, "candidate");
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.NotComparable, comparison.Classification);
    return Task.CompletedTask;
}

static Task ProfileValidationRejectsTamperedApplicationAggregate()
{
    var profile = DefaultEvaluationWeights.Create();
    var report = Score(PerfectScenario());
    var source = report.Applications.Single();
    var dimensions = source.Dimensions.Select(value =>
        value.Dimension == AccessibilityDimension.Discoverability
            ? value with
            {
                EligibleUnits = value.EligibleUnits + 1,
                PassedUnits = value.PassedUnits + 1
            }
            : value).ToArray();
    var application = source with
    {
        Dimensions = dimensions
    };
    Assert.Code(
        "EVALUATION_REPORT_APPLICATION_AGGREGATE_INVALID",
        () => EvaluationReportValidator.Validate(
            report with { Applications = [application] },
            profile));
    return Task.CompletedTask;
}

static Task ProfileValidationRejectsTamperedReportAggregate()
{
    var profile = DefaultEvaluationWeights.Create();
    var report = Score(PerfectScenario());
    Assert.Code(
        "EVALUATION_REPORT_AGGREGATE_INVALID",
        () => EvaluationReportValidator.Validate(
            report with { Score = report.Score!.Value - 1 },
            profile));
    return Task.CompletedTask;
}

static Task ProfileValidationRejectsRecommendationFindingDrift()
{
    var profile = DefaultEvaluationWeights.Create();
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { NamedElements = 80 }
    };
    var report = Score(scenario);
    var original = report.Recommendations.Single();
    var findingCodes = Array.Empty<EvaluationFindingCode>();
    var recommendation = original with
    {
        FindingCodes = findingCodes,
        RecommendationId = RecommendationId(
            original.ApplicationAlias,
            original.Kind,
            findingCodes)
    };
    Assert.Code(
        "EVALUATION_RECOMMENDATION_FINDINGS_INVALID",
        () => EvaluationReportValidator.Validate(
            report with { Recommendations = [recommendation] },
            profile));
    return Task.CompletedTask;
}

static Task SnapshotExtractionDetectsSafety()
{
    var state = new UiElementState(
        Enabled: true,
        Offscreen: false,
        Focused: false,
        KeyboardFocusable: true,
        Password: true,
        ReadOnly: false);
    var first = Element("one", null, state, "duplicate", "secret-ui-name", "secret-value");
    var second = Element("two", "one", state with { Password = false }, "duplicate", "second", null);
    var snapshot = new UiSnapshot(
        "snapshot",
        DateTimeOffset.UtcNow,
        new UiWindow("one", "private-title", 1, "process", 1),
        null,
        [first, second],
        false,
        12,
        1_200);
    var evidence = SnapshotEvidenceExtractor.Extract(snapshot);
    Assert.Equal(0, evidence.StableIdentityElements);
    Assert.Equal(1, evidence.PasswordValueExposureCount);
    return Task.CompletedTask;
}

static Task ObservationExtractionPreservesMetrics()
{
    var metrics = new UiObservationMetrics(
        SignalsReceived: 10,
        SignalsCoalesced: 1,
        SignalsDropped: 2,
        CapturesAttempted: 4,
        CapturesSucceeded: 4,
        CapturesFailed: 0,
        CapturesTimedOut: 0,
        ConsecutiveFailures: 0,
        LastCaptureDurationMs: 10,
        AverageCaptureDurationMs: 10,
        MaximumCaptureDurationMs: 10,
        LastElementCount: 5,
        LastSnapshotTruncated: false);
    var status = new UiObservationSessionStatus(
        "session",
        1,
        DateTimeOffset.UtcNow,
        null,
        UiObservationSessionState.Running,
        "snapshot",
        1,
        1,
        1,
        metrics,
        null,
        null);
    var change = new UiObservationChangeSummary(0, 0, 1, false, false);
    var pageEvent = new UiObservationEvent(
        1,
        "session",
        DateTimeOffset.UtcNow,
        UiObservationEventKind.SnapshotCaptured,
        UiObservationSessionState.Running,
        [UiObservationSignalKind.PropertyChanged],
        "snapshot",
        change,
        metrics);
    var evidence = ObservationEvidenceExtractor.Extract(status, [pageEvent], 1);
    Assert.Equal(10L, evidence.SignalsReceived);
    Assert.Equal(2L, evidence.SignalsDropped);
    Assert.Equal(1L, evidence.ObservedSemanticChanges);
    return Task.CompletedTask;
}

static Task FindingIdsAreDeterministic()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { NamedElements = 10 }
    };
    var first = EvaluationFindingEngine.Evaluate(
        scenario,
        DefaultEvaluationWeights.Create());
    var second = EvaluationFindingEngine.Evaluate(
        scenario,
        DefaultEvaluationWeights.Create());
    Assert.Equal(first[0].FindingId, second[0].FindingId);
    return Task.CompletedTask;
}

static Task TransportMismatchIsProductDefect()
{
    var scenario = PerfectScenario() with
    {
        Transport = new TransportEvaluationEvidence(10, 8, 1, 0)
    };
    var report = Score(scenario);
    var finding = report.Applications.Single().Findings.Single(value =>
        value.Code == EvaluationFindingCode.TransportMismatch);
    Assert.Equal(EvaluationFindingOrigin.AgentAccess, finding.Origin);
    Assert.Equal(
        AdapterRecommendationKind.AgentAccessCorrection,
        report.Recommendations.Single().Kind);
    return Task.CompletedTask;
}

static Task RunGroupsApplications()
{
    var first = PerfectScenario("sample", "scenario-one");
    var second = PerfectScenario("sample", "scenario-two");
    var report = AccessibilityScorer.ScoreRun(
        Run("run", [first, second]),
        DefaultEvaluationWeights.Create());
    Assert.Equal(1, report.Applications.Count);
    Assert.Equal(2, report.Applications[0].ScenarioIds.Count);
    return Task.CompletedTask;
}

static Task MarkdownReportIsPrivacySafe()
{
    var report = Score(PerfectScenario());
    var markdown = EvaluationReportFormatter.ToMarkdown(report);
    Assert.False(markdown.Contains("secret-ui-name", StringComparison.Ordinal));
    Assert.False(markdown.Contains("secret-value", StringComparison.Ordinal));
    Assert.False(markdown.Contains("C:\\", StringComparison.Ordinal));
    return Task.CompletedTask;
}

static Task RunRejectsWeightProfileMismatch()
{
    var run = Run("run", [PerfectScenario()]) with
    {
        WeightProfileId = "other-profile"
    };
    Assert.Code("EVALUATION_WEIGHT_PROFILE_MISMATCH", () =>
        AccessibilityScorer.ScoreRun(run, DefaultEvaluationWeights.Create()));
    return Task.CompletedTask;
}

static Task RunRejectsConflictingFingerprints()
{
    var first = PerfectScenario("sample", "scenario-one");
    var second = PerfectScenario("sample", "scenario-two") with
    {
        ApplicationFingerprint = new string('c', 64)
    };
    Assert.Code("EVALUATION_APPLICATION_FINGERPRINT_CONFLICT", () =>
        EvaluationValidators.ValidateRunEvidence(Run("run", [first, second])));
    return Task.CompletedTask;
}

static Task MixedFingerprintsPreserveKnownIdentity()
{
    var first = PerfectScenario("sample", "scenario-one");
    var second = PerfectScenario("sample", "scenario-two") with
    {
        ApplicationFingerprint = null
    };
    var report = AccessibilityScorer.ScoreRun(
        Run("run", [first, second]),
        DefaultEvaluationWeights.Create());
    Assert.Equal(first.ApplicationFingerprint, report.Applications.Single().ApplicationFingerprint);
    return Task.CompletedTask;
}

static Task BlockedCollectionRejectsEvidence()
{
    var scenario = PerfectScenario() with
    {
        CollectionStatus = EvaluationCollectionStatus.Blocked,
        Limitations = [EvaluationLimitationCode.WindowUnavailable]
    };
    Assert.Code("EVALUATION_UNEVALUATED_EVIDENCE_INVALID", () =>
        EvaluationValidators.ValidateScenarioEvidence(scenario));
    return Task.CompletedTask;
}

static Task BlockedCollectionRemainsBlocked()
{
    var scenario = BlockedScenario();
    var report = Score(scenario);
    Assert.Equal(EvaluationStatus.Blocked, report.Status);
    Assert.Equal(EvaluationStatus.Blocked, report.Applications.Single().Status);
    Assert.Equal<int?>(null, report.Score);
    Assert.True(report.Applications.Single().Findings.Any(value =>
        value.Code == EvaluationFindingCode.EvidenceInsufficient
        && value.Origin == EvaluationFindingOrigin.Environment));
    return Task.CompletedTask;
}

static Task DuplicateIdentitiesProduceFinding()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with
        {
            StableIdentityElements = 98,
            DuplicateIdentityElements = 2
        }
    };
    var finding = Score(scenario).Applications.Single().Findings.Single(value =>
        value.Code == EvaluationFindingCode.DuplicateIdentity);
    Assert.Equal(2L, finding.EvidenceCount);
    return Task.CompletedTask;
}

static Task RelationshipExtractionCountsEligibleOnly()
{
    var element = Element(
        "root",
        null,
        new UiElementState(true, false, false, false, false, true),
        "fingerprint",
        "name",
        null);
    var snapshot = new UiSnapshot(
        "snapshot",
        DateTimeOffset.UtcNow,
        new UiWindow("root", "private-title", 1, "process", 1),
        null,
        [element],
        false,
        12,
        1_200);
    var evidence = SnapshotEvidenceExtractor.Extract(snapshot);
    Assert.Equal(0, evidence.RelationshipEligibleElements);
    Assert.Equal(0, evidence.RelationshipEvidenceElements);
    return Task.CompletedTask;
}

static Task ObservationNoiseRemainsExplicit()
{
    var scenario = PerfectScenario() with
    {
        Observation = new ObservationEvaluationEvidence(
            10, 2, 1, 4, 4, 0, 0, 1, 1, 1, 0)
    };
    var findings = Score(scenario).Applications.Single().Findings;
    Assert.True(findings.Any(value =>
        value.Code == EvaluationFindingCode.ObservationNoisyOrDropped));
    Assert.True(findings.Any(value =>
        value.Code == EvaluationFindingCode.ObservationUnexpectedChange));
    return Task.CompletedTask;
}

static Task ActionFailuresRetainOrigin()
{
    var scenario = PerfectScenario() with
    {
        Action = new ActionEvaluationEvidence(10, 10, 8, 8, 1, 1)
    };
    var findings = Score(scenario).Applications.Single().Findings;
    foreach (var code in new[]
    {
        EvaluationFindingCode.ActionOutcomeUnknown,
        EvaluationFindingCode.ActionUnexpectedlyDenied
    })
    {
        Assert.Equal(
            EvaluationFindingOrigin.AgentAccess,
            findings.Single(value => value.Code == code).Origin);
    }
    return Task.CompletedTask;
}

static Task TransportPrivacyFailureBlocks()
{
    var scenario = PerfectScenario() with
    {
        Transport = new TransportEvaluationEvidence(10, 9, 1, 1)
    };
    var report = Score(scenario);
    var finding = report.Applications.Single().Findings.Single(value =>
        value.Code == EvaluationFindingCode.TransportPrivacyFailure);
    Assert.Equal(EvaluationFindingSeverity.Critical, finding.Severity);
    Assert.True(finding.ReleaseBlocking);
    Assert.Equal(EvaluationStatus.Blocked, report.Status);
    return Task.CompletedTask;
}

static Task ReportRejectsDuplicateDimensions()
{
    var report = Score(PerfectScenario());
    var dimensions = report.Scenarios[0].Dimensions.ToArray();
    dimensions[1] = dimensions[0];
    var invalid = report with
    {
        Scenarios = [report.Scenarios[0] with { Dimensions = dimensions }]
    };
    Assert.Code("EVALUATION_DIMENSION_SCORECARD_INVALID", () =>
        EvaluationValidators.ValidateRunReport(invalid));
    return Task.CompletedTask;
}

static Task ReportRejectsDuplicateFindings()
{
    var report = Score(PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { NamedElements = 80 }
    });
    var scenario = report.Scenarios.Single();
    var finding = scenario.Findings.First();
    var invalid = report with
    {
        Scenarios = [scenario with { Findings = [finding, finding] }]
    };
    Assert.Code("EVALUATION_FINDING_INVALID", () =>
        EvaluationValidators.ValidateRunReport(invalid));
    return Task.CompletedTask;
}

static Task ReportRoundTripIsValid()
{
    var report = Score(PerfectScenario());
    var roundTrip = EvaluationJson.Deserialize<EvaluationRunReport>(
        EvaluationJson.Serialize(report));
    EvaluationValidators.ValidateRunReport(roundTrip);
    Assert.Equal(
        Convert.ToHexString(EvaluationJson.Serialize(report)),
        Convert.ToHexString(EvaluationJson.Serialize(roundTrip)));
    return Task.CompletedTask;
}

static Task MaximumEvidenceBoundsAreSafe()
{
    var maximum = AgentAccessEvaluationVersion.MaximumEvidenceUnits;
    var snapshot = PerfectScenario().Snapshot with
    {
        TotalElements = maximum,
        EligibleNameElements = maximum,
        NamedElements = maximum,
        KnownRoleElements = maximum,
        StructuredElements = maximum,
        StableIdentityElements = maximum,
        DuplicateIdentityElements = 0,
        StatefulElements = maximum,
        StatefulEvidenceElements = maximum,
        ValueEligibleElements = maximum,
        ValueEvidenceElements = maximum,
        InteractiveElements = maximum,
        InteractiveWithActions = maximum,
        FocusableElements = maximum,
        FocusSemanticsElements = maximum,
        RelationshipEligibleElements = maximum,
        RelationshipEvidenceElements = maximum,
        CustomSurfaceElements = 0,
        EmptyBoundsElements = 0,
        PasswordElements = 0,
        PasswordValueExposureCount = 0,
        LegacyAccessibilitySignalElements = 0
    };
    _ = Score(PerfectScenario() with { Snapshot = snapshot });
    Assert.Code("EVALUATION_SNAPSHOT_EVIDENCE_INVALID", () =>
        EvaluationValidators.ValidateScenarioEvidence(
            PerfectScenario() with
            {
                Snapshot = snapshot with { TotalElements = maximum + 1 }
            }));
    return Task.CompletedTask;
}

static Task MidpointRoundingIsAwayFromZero()
{
    var scenario = PerfectScenario() with
    {
        RequiredDimensions = [AccessibilityDimension.Discoverability],
        Snapshot = EmptySnapshot() with
        {
            TotalElements = 8,
            EligibleNameElements = 8,
            NamedElements = 1
        },
        Observation = null,
        Action = null,
        Provider = null,
        Transport = null
    };
    var scorecard = AccessibilityScorer.ScoreScenario(
        scenario,
        DefaultEvaluationWeights.Create());
    Assert.Equal(
        13,
        scorecard.Dimensions.Single(value =>
            value.Dimension == AccessibilityDimension.Discoverability).Score);
    return Task.CompletedTask;
}

static Task LowCoverageHighScoreIsWithheld()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = EmptySnapshot() with
        {
            TotalElements = 1,
            EligibleNameElements = 1,
            NamedElements = 1,
            KnownRoleElements = 1,
            StructuredElements = 1,
            StableIdentityElements = 1
        },
        Observation = null,
        Action = null,
        Provider = null,
        Transport = null
    };
    var scorecard = AccessibilityScorer.ScoreScenario(
        scenario,
        DefaultEvaluationWeights.Create());
    Assert.Equal<int?>(null, scorecard.Score);
    Assert.Equal(
        100,
        scorecard.Dimensions.Single(value =>
            value.Dimension == AccessibilityDimension.Discoverability).Score);
    Assert.True(scorecard.Coverage < 60);
    return Task.CompletedTask;
}

static Task HighCoverageCriticalKeepsScore()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with
        {
            PasswordValueExposureCount = 1
        }
    };
    var report = Score(scenario);
    Assert.True(report.Score is not null);
    Assert.True(report.Coverage >= 60);
    Assert.Equal(EvaluationStatus.Blocked, report.Status);
    return Task.CompletedTask;
}

static Task ProviderInstabilityLowersConfidence()
{
    var stable = AccessibilityScorer.ScoreScenario(
        PerfectScenario(),
        DefaultEvaluationWeights.Create());
    var unstable = AccessibilityScorer.ScoreScenario(
        PerfectScenario() with
        {
            Provider = new ProviderEvaluationEvidence(20, 15, 3, 2, 1, 1, false)
        },
        DefaultEvaluationWeights.Create());
    var stableProvider = stable.Dimensions.Single(value =>
        value.Dimension == AccessibilityDimension.ProviderStability);
    var unstableProvider = unstable.Dimensions.Single(value =>
        value.Dimension == AccessibilityDimension.ProviderStability);
    Assert.True(unstableProvider.Confidence < stableProvider.Confidence);
    return Task.CompletedTask;
}

static Task ComparisonBelowThresholdIsUnchanged()
{
    var baseline = Score(PerfectScenario(), "baseline");
    var candidate = Score(PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { NamedElements = 89 }
    }, "candidate");
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Unchanged, comparison.Classification);
    return Task.CompletedTask;
}

static Task NewCriticalFindingOverridesImprovement()
{
    var baseline = Score(PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { NamedElements = 10 }
    }, "baseline");
    var candidate = Score(PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with
        {
            PasswordValueExposureCount = 1
        }
    }, "candidate");
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Regression, comparison.Classification);
    Assert.True(comparison.NewFindings.Contains(
        EvaluationFindingCode.PasswordValueExposed));
    return Task.CompletedTask;
}

static Task ComparisonPreservesFindingIdentities()
{
    var baseline = Score(PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { NamedElements = 80 }
    }, "baseline");
    var candidate = Score(PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with { KnownRoleElements = 80 }
    }, "candidate");
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.True(comparison.NewFindingIds.Count > 0);
    Assert.True(comparison.ResolvedFindingIds.Count > 0);
    Assert.True(comparison.NewFindings.Contains(EvaluationFindingCode.UnknownRole));
    Assert.True(comparison.ResolvedFindings.Contains(
        EvaluationFindingCode.MissingAccessibleName));
    return Task.CompletedTask;
}

static Task AnyFingerprintConflictIsNotComparable()
{
    var baseline = AccessibilityScorer.ScoreRun(
        Run("baseline", [
            PerfectScenario("compatible", "compatible-one"),
            PerfectScenario("conflict", "conflict-one")]),
        DefaultEvaluationWeights.Create());
    var candidate = AccessibilityScorer.ScoreRun(
        Run("candidate", [
            PerfectScenario("compatible", "compatible-two"),
            PerfectScenario("conflict", "conflict-two") with
            {
                ApplicationFingerprint = new string('c', 64)
            }]),
        DefaultEvaluationWeights.Create());
    var comparison = EvaluationComparer.Compare(
        baseline,
        candidate,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.NotComparable, comparison.Classification);
    return Task.CompletedTask;
}

static Task ApplicationAggregationPreservesUnevaluated()
{
    var first = PerfectScenario("sample", "scenario-one");
    var second = PerfectScenario("sample", "scenario-two") with
    {
        RequiredDimensions = [AccessibilityDimension.Discoverability],
        Observation = null,
        Action = null,
        Provider = null,
        Transport = null
    };
    var report = AccessibilityScorer.ScoreRun(
        Run("run", [first, second]),
        DefaultEvaluationWeights.Create());
    var transport = report.Applications.Single().Dimensions.Single(value =>
        value.Dimension == AccessibilityDimension.TransportEquivalence);
    Assert.Equal(50, transport.Coverage);
    return Task.CompletedTask;
}

static Task ReportOrderingIsDeterministic()
{
    var run = Run("run", [
        PerfectScenario("zeta", "scenario-z"),
        PerfectScenario("alpha", "scenario-b"),
        PerfectScenario("alpha", "scenario-a")]);
    var first = AccessibilityScorer.ScoreRun(run, DefaultEvaluationWeights.Create());
    var second = AccessibilityScorer.ScoreRun(run, DefaultEvaluationWeights.Create());
    Assert.Equal(
        Convert.ToHexString(EvaluationJson.Serialize(first)),
        Convert.ToHexString(EvaluationJson.Serialize(second)));
    Assert.Equal("alpha", first.Applications[0].ApplicationAlias);
    Assert.Equal("scenario-a", first.Scenarios[0].ScenarioId);
    return Task.CompletedTask;
}

static Task FallbackRequiresExplicitEvidence()
{
    var application = Score(PerfectScenario()).Applications.Single();
    var finding = new EvaluationFinding(
        new string('d', 64),
        EvaluationFindingCode.SemanticAdapterExhausted,
        EvaluationFindingSeverity.Error,
        EvaluationFindingOrigin.Evidence,
        AccessibilityDimension.Structure,
        application.ApplicationAlias,
        application.ScenarioIds.Single(),
        1,
        1);
    var recommendation = AdapterRecommendationEngine.Recommend(
        application with { Findings = [finding] },
        [PerfectScenario()]);
    Assert.Equal(
        AdapterRecommendationKind.FallbackPerceptionCandidate,
        recommendation.Kind);
    Assert.True(recommendation.RequiresOwnerDecision);

    var unreviewed = AdapterRecommendationEngine.Recommend(
        application with
        {
            Findings = [finding with { Origin = EvaluationFindingOrigin.Application }]
        },
        [PerfectScenario()]);
    Assert.False(unreviewed.Kind == AdapterRecommendationKind.FallbackPerceptionCandidate);
    return Task.CompletedTask;
}

static Task LegacySignalsTakePrecedence()
{
    var scenario = PerfectScenario() with
    {
        Snapshot = PerfectScenario().Snapshot with
        {
            CustomSurfaceElements = 100,
            LegacyAccessibilitySignalElements = 1
        }
    };
    Assert.Equal(
        AdapterRecommendationKind.LegacyAccessibilityAdapter,
        Score(scenario).Recommendations.Single().Kind);
    return Task.CompletedTask;
}

static Task ZeroEligibleUnitsRemainNotEvaluated()
{
    var scenario = PerfectScenario() with
    {
        RequiredDimensions = [AccessibilityDimension.Discoverability],
        Snapshot = EmptySnapshot(),
        Observation = null,
        Action = null,
        Provider = null,
        Transport = null
    };
    var dimension = AccessibilityScorer.ScoreScenario(
        scenario,
        DefaultEvaluationWeights.Create()).Dimensions.Single(value =>
            value.Dimension == AccessibilityDimension.Discoverability);
    Assert.Equal(EvaluationStatus.NotEvaluated, dimension.Status);
    Assert.Equal<int?>(null, dimension.Score);
    return Task.CompletedTask;
}

static ScenarioEvaluationEvidence BlockedScenario() =>
    PerfectScenario() with
    {
        CollectionStatus = EvaluationCollectionStatus.Blocked,
        Limitations = [EvaluationLimitationCode.WindowUnavailable],
        Snapshot = EmptySnapshot(),
        Observation = null,
        Action = null,
        Provider = new ProviderEvaluationEvidence(1, 0, 1, 0, 0, 0, false),
        Transport = null
    };

static EvaluationPlan DefaultPlan() => new(
    AgentAccessEvaluationVersion.Schema,
    "plan",
    "agentaccess-semantic-score-1",
    new string('a', 40),
    null,
    DateTimeOffset.Parse("2026-08-28T00:00:00Z"),
    new EvaluationPrivacyPolicy(),
    [
        new EvaluationScenarioPlan(
            "scenario-one",
            "sample",
            new string('b', 64),
            ScenarioMutationPolicy.SampleTargetOnly,
            Enum.GetValues<AccessibilityDimension>())
    ]);

static ScenarioEvaluationEvidence PerfectScenario(
    string alias = "sample",
    string scenarioId = "scenario-one") => new(
    AgentAccessEvaluationVersion.Schema,
    scenarioId,
    alias,
    new string('b', 64),
    ScenarioMutationPolicy.SampleTargetOnly,
    EvaluationCollectionStatus.Evaluated,
    "installed-stable",
    "windows-interactive",
    Enum.GetValues<AccessibilityDimension>(),
    [],
    new SnapshotEvaluationEvidence(
        100,
        90,
        90,
        100,
        100,
        100,
        0,
        30,
        30,
        20,
        20,
        20,
        20,
        15,
        15,
        80,
        80,
        0,
        0,
        2,
        0,
        0,
        false),
    new ObservationEvaluationEvidence(100, 0, 0, 20, 20, 0, 0, 10, 10, 0, 0),
    new ActionEvaluationEvidence(10, 10, 10, 10, 0, 0),
    new ProviderEvaluationEvidence(20, 20, 0, 0, 0, 0, true),
    new TransportEvaluationEvidence(10, 10, 0, 0),
    100);

static SnapshotEvaluationEvidence EmptySnapshot() => new(
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false);

static EvaluationRunEvidence Run(
    string runId,
    IReadOnlyList<ScenarioEvaluationEvidence> scenarios) => new(
    AgentAccessEvaluationVersion.Schema,
    runId,
    "plan",
    "agentaccess-semantic-score-1",
    new string('a', 40),
    null,
    DateTimeOffset.Parse("2026-08-28T00:00:00Z"),
    DateTimeOffset.Parse("2026-08-28T00:01:00Z"),
    scenarios);

static EvaluationRunReport Score(
    ScenarioEvaluationEvidence scenario,
    string runId = "run") =>
    AccessibilityScorer.ScoreRun(
        Run(runId, [scenario]),
        DefaultEvaluationWeights.Create());

static string RecommendationId(
    string applicationAlias,
    AdapterRecommendationKind kind,
    IReadOnlyList<EvaluationFindingCode> findingCodes) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(
            '|',
            applicationAlias,
            kind,
            string.Join(',', findingCodes)))))
        .ToLowerInvariant();

static UiElement Element(
    string id,
    string? parentId,
    UiElementState state,
    string fingerprint,
    string name,
    string? value) => new(
        id,
        parentId,
        "edit",
        name,
        value,
        id,
        "Edit",
        "WPF",
        "edit",
        new UiBounds(0, 0, 100, 20),
        state,
        ["Value"],
        [UiActionKind.Focus, UiActionKind.SetValue],
        [],
        parentId is null ? 0 : 1,
        1,
        1,
        [1],
        fingerprint);

internal sealed record TestCase(string Name, Func<Task> Run);

internal static class Assert
{
    public static void True(bool value, string? message = null)
    {
        if (!value)
        {
            throw new InvalidOperationException(message ?? "Expected true.");
        }
    }

    public static void False(bool value, string? message = null) =>
        True(!value, message ?? "Expected false.");

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', received '{actual}'.");
        }
    }

    public static void Code(string code, Action action)
    {
        try
        {
            action();
            throw new InvalidOperationException("Expected " + code);
        }
        catch (EvaluationContractException ex)
        {
            Equal(code, ex.ErrorCode);
        }
    }
}
