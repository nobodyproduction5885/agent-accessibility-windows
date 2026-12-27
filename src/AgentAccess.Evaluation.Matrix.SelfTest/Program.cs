using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;
using AgentAccess.Evaluation.Matrix;
using System.Text;

const string StableFingerprint =
    "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

var tests = new List<TestCase>
{
    new("resume rejects matrix plan content drift", MatrixPlanContentDrift),
    new("resume rejects sufficiency profile content drift", ProfileContentDrift),
    new("matrix compare recomputes summaries from ledgers", CompareRecomputesLedgers),
    new("matrix comparison detects dimension regression", DimensionRegression),
    new("matrix comparison preserves finding origin changes", OriginRegression),
    new("maximum attempts has explicit retry semantics", DeterministicRetrySemantics),
    new("fixed recipe catalog is exact and bounded", FixedRecipeCatalogIsExact),
    new("strict matrix JSON rejects unknown duplicate and numeric enum", StrictJsonRejectsInvalidDocuments),
    new("matrix contracts expose no arbitrary activation data", ContractsExcludeArbitraryActivation),
    new("matrix plan rejects unknown recipe", PlanRejectsUnknownRecipe),
    new("matrix plan rejects duplicate alias", PlanRejectsDuplicateAlias),
    new("sufficiency profile rejects impossible thresholds", ProfileRejectsImpossibleThresholds),
    new("three stable attempts produce sufficient evidence", StableAttemptsAreSufficient),
    new("warmup attempts are excluded from sufficiency", WarmupIsExcluded),
    new("two evaluated plus one blocked attempt remain measurable", PartialBlockedEvidenceIsMeasured),
    new("one high score remains insufficient evidence", SingleHighScoreIsInsufficient),
    new("unknown application identity remains insufficient", UnknownIdentityIsInsufficient),
    new("drifting application identity remains insufficient", DriftingIdentityIsInsufficient),
    new("score variance prevents sufficiency", ScoreVariancePreventsSufficiency),
    new("dimension variance prevents sufficiency", DimensionVariancePreventsSufficiency),
    new("cleanup failure blocks the matrix result", CleanupFailureBlocks),
    new("critical finding prevents sufficiency", CriticalFindingPreventsSufficiency),
    new("stable clean evidence recommends no adapter", StableCleanEvidenceNeedsNoAdapter),
    new("persistent AgentAccess failure recommends correction", ProductFailureRecommendsCorrection),
    new("persistent application evidence recommends semantic adapter", SemanticAdapterIsRanked),
    new("stable legacy evidence recommends legacy adapter", LegacyAdapterIsRanked),
    new("stable unsupported evidence recommends unsupported surface", UnsupportedSurfaceIsRanked),
    new("intermittent findings remain distinct", IntermittentFindingIsTracked),
    new("finding code and origin pairs remain distinct and ordered", FindingOriginsRemainDistinct),
    new("matrix comparison detects regression", MatrixComparisonDetectsRegression),
    new("matrix comparison detects improvement", MatrixComparisonDetectsImprovement),
    new("matrix comparison keeps below-threshold movement unchanged", MatrixComparisonKeepsSmallMovementUnchanged),
    new("matrix comparison treats a new critical origin as regression", MatrixComparisonDetectsNewCriticalOrigin),
    new("matrix comparison classifies new and resolved findings", MatrixComparisonClassifiesFindingMovement),
    new("matrix comparison rejects fingerprint drift", MatrixComparisonRejectsFingerprintDrift),
    new("matrix comparison rejects application set drift", MatrixComparisonRejectsApplicationSetDrift),
    new("median calculation is deterministic", MedianIsDeterministic),
    new("even median rounds midpoint away from zero", EvenMedianRoundsAwayFromZero),
    new("maximum bounded attempt aggregation is overflow safe", MaximumAttemptAggregationIsBounded),
    new("attempt ledger rejects hash tampering", AttemptLedgerRejectsTampering),
    new("resume rejects source binding conflict", ResumeRejectsBindingConflict),
    new("duplicate attempt identity is rejected", DuplicateAttemptIsRejected),
    new("summary validation rejects aggregate tampering", SummaryRejectsTampering),
    new("unstable recommendations prevent sufficiency", RecommendationInstabilityPreventsSufficiency),
    new("fallback candidate remains owner gated", FallbackCandidateRequiresOwner),
    new("preexisting targets are never owned", ExistingTargetsAreNeverOwned),
    new("matrix evidence rejects forbidden existing attachment", ExistingAttachmentIsRejected),
    new("blocked attempt cannot claim completed lifecycle", BlockedCompletedLifecycleIsRejected)
};

if (args.SequenceEqual(new[] { "--write-examples" }))
{
    WriteMatrixExamples();
    return 0;
}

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

Console.WriteLine($"Matrix self-tests: {tests.Count - failures.Count}/{tests.Count} passed");
return failures.Count == 0 ? 0 : 1;

static Task FixedRecipeCatalogIsExact()
{
    var recipes = FixedMatrixRecipeCatalog.Create();
    MatrixValidators.ValidateRecipeCatalog(recipes);
    Assert.Equal(8, recipes.Count);
    Assert.Equal(1, recipes.Count(value => value.AllowMutation));
    Assert.Equal(
        MatrixApplicationTarget.SampleTarget,
        recipes.Single(value => value.AllowMutation).Target);
    Assert.True(recipes.All(value =>
        value.OwnershipPolicy != MatrixOwnershipPolicy.OwnLaunchedProcessOnly
        || value.AllowLaunch));
    return Task.CompletedTask;
}

static Task StrictJsonRejectsInvalidDocuments()
{
    var plan = Encoding.UTF8.GetString(EvaluationJson.Serialize(DefaultPlan()));
    Assert.EvaluationCode("EVALUATION_JSON_INVALID", () =>
        EvaluationJson.Deserialize<MatrixPlan>(Encoding.UTF8.GetBytes(
            plan.Insert(1, "\"unexpected\":true,"))));
    Assert.EvaluationCode("EVALUATION_JSON_INVALID", () =>
        EvaluationJson.Deserialize<MatrixPlan>(Encoding.UTF8.GetBytes(
            plan.Insert(1, "\"schemaVersion\":\"1.0\","))));
    var recipe = Encoding.UTF8.GetString(EvaluationJson.Serialize(
        FixedMatrixRecipeCatalog.Create()[0]));
    Assert.EvaluationCode("EVALUATION_JSON_INVALID", () =>
        EvaluationJson.Deserialize<MatrixApplicationRecipe>(
            Encoding.UTF8.GetBytes(recipe.Replace(
                "\"target\":\"sampleTarget\"",
                "\"target\":0",
                StringComparison.Ordinal))));
    return Task.CompletedTask;
}

static Task ContractsExcludeArbitraryActivation()
{
    var forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Executable", "ExecutablePath", "Command", "CommandLine", "Uri",
        "Arguments", "WorkingDirectory", "Environment", "ProcessId",
        "WindowTitle"
    };
    var properties = new[]
    {
        typeof(MatrixPlan),
        typeof(MatrixApplicationPlan),
        typeof(MatrixApplicationRecipe)
    }.SelectMany(value => value.GetProperties())
        .Select(value => value.Name)
        .ToArray();
    Assert.True(properties.All(value => !forbidden.Contains(value)));
    return Task.CompletedTask;
}

static Task PlanRejectsUnknownRecipe()
{
    var invalid = DefaultPlan() with
    {
        Applications = [DefaultPlan().Applications[0] with { RecipeId = "unknown-v1" }]
    };
    Assert.Code("MATRIX_PLAN_APPLICATION_INVALID", () =>
        MatrixValidators.ValidatePlan(invalid, FixedMatrixRecipeCatalog.Create()));
    return Task.CompletedTask;
}

static Task PlanRejectsDuplicateAlias()
{
    var application = DefaultPlan().Applications[0];
    var invalid = DefaultPlan() with
    {
        Applications = [application, application with { RecipeId = "notepad-v1" }]
    };
    Assert.Code("MATRIX_PLAN_APPLICATION_INVALID", () =>
        MatrixValidators.ValidatePlan(invalid, FixedMatrixRecipeCatalog.Create()));
    return Task.CompletedTask;
}

static Task ProfileRejectsImpossibleThresholds()
{
    var invalid = DefaultMatrixSufficiencyProfile.Create() with
    {
        MinimumMeasuredAttempts = 2,
        MinimumEvaluatedAttempts = 3
    };
    Assert.Code("MATRIX_SUFFICIENCY_PROFILE_INVALID", () =>
        MatrixValidators.ValidateSufficiencyProfile(invalid));
    return Task.CompletedTask;
}

static Task StableAttemptsAreSufficient()
{
    var summary = Summary(
        Attempt(1, score: 90),
        Attempt(2, score: 91),
        Attempt(3, score: 92));
    var application = summary.Applications.Single();
    Assert.Equal(MatrixEvidenceSufficiency.Sufficient, application.Sufficiency);
    Assert.True(application.FingerprintStable);
    Assert.Equal(91, application.Score.Median);
    return Task.CompletedTask;
}

static Task WarmupIsExcluded()
{
    var warmup = Attempt(1, score: 0) with
    {
        Warmup = true,
        AttemptId = "sample-target-warmup-1",
        EvaluationRunId = "sample-target-warmup-evaluation-1"
    };
    var attempts = new[] { warmup, Attempt(1), Attempt(2), Attempt(3) };
    var summary = MatrixSufficiencyEvaluator.Summarize(
        "matrix-run",
        DefaultPlan(),
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create(),
        FixedMatrixRecipeCatalog.Create(),
        attempts);
    var application = summary.Applications.Single();
    Assert.Equal(1, application.WarmupAttempts);
    Assert.Equal(90, application.Score.Median);
    Assert.Equal(MatrixEvidenceSufficiency.Sufficient, application.Sufficiency);
    return Task.CompletedTask;
}

static Task PartialBlockedEvidenceIsMeasured()
{
    var application = Summary(
        Attempt(1),
        Attempt(2),
        BlockedAttempt(3)).Applications.Single();
    Assert.Equal(2, application.EvaluatedAttempts);
    Assert.Equal(1, application.BlockedAttempts);
    Assert.Equal(MatrixEvidenceSufficiency.Sufficient, application.Sufficiency);
    return Task.CompletedTask;
}

static Task SingleHighScoreIsInsufficient()
{
    var application = Summary(Attempt(1, score: 100)).Applications.Single();
    Assert.Equal(MatrixEvidenceSufficiency.Insufficient, application.Sufficiency);
    Assert.Equal(MatrixDecisionKind.InsufficientEvidence, application.Decision.Kind);
    return Task.CompletedTask;
}

static Task UnknownIdentityIsInsufficient()
{
    var application = Summary(
        Attempt(1, fingerprint: null),
        Attempt(2, fingerprint: null),
        Attempt(3, fingerprint: null)).Applications.Single();
    Assert.False(application.FingerprintStable);
    Assert.Equal(MatrixEvidenceSufficiency.Insufficient, application.Sufficiency);
    return Task.CompletedTask;
}

static Task DriftingIdentityIsInsufficient()
{
    var application = Summary(
        Attempt(1),
        Attempt(2, fingerprint: new string('c', 64)),
        Attempt(3)).Applications.Single();
    Assert.False(application.FingerprintStable);
    Assert.Equal(MatrixEvidenceSufficiency.Insufficient, application.Sufficiency);
    return Task.CompletedTask;
}

static Task ScoreVariancePreventsSufficiency()
{
    var application = Summary(
        Attempt(1, score: 60),
        Attempt(2, score: 80),
        Attempt(3, score: 100)).Applications.Single();
    Assert.Equal(40, application.Score.Range);
    Assert.Equal(MatrixEvidenceSufficiency.Insufficient, application.Sufficiency);
    return Task.CompletedTask;
}

static Task DimensionVariancePreventsSufficiency()
{
    var application = Summary(
        Attempt(1, score: 70),
        AttemptWithDimensionPair(2, 40, 100),
        Attempt(3, score: 70)).Applications.Single();
    Assert.Equal(0, application.Score.Range);
    Assert.Equal(30, application.Dimensions.Single(value =>
        value.Dimension == AccessibilityDimension.Structure).Score.Range);
    Assert.Equal(MatrixEvidenceSufficiency.Insufficient, application.Sufficiency);
    return Task.CompletedTask;
}

static Task CleanupFailureBlocks()
{
    var application = Summary(
        Attempt(1, cleanupSucceeded: false),
        Attempt(2),
        Attempt(3)).Applications.Single();
    Assert.Equal(MatrixEvidenceSufficiency.Blocked, application.Sufficiency);
    Assert.Equal(MatrixDecisionKind.EnvironmentalBlocker, application.Decision.Kind);
    return Task.CompletedTask;
}

static Task CriticalFindingPreventsSufficiency()
{
    var finding = Finding(
        EvaluationFindingCode.PasswordValueExposed,
        EvaluationFindingOrigin.AgentAccess,
        EvaluationFindingSeverity.Critical);
    var application = Summary(
        Attempt(1, findings: [finding]),
        Attempt(2, findings: [finding]),
        Attempt(3, findings: [finding])).Applications.Single();
    Assert.Equal(MatrixEvidenceSufficiency.Insufficient, application.Sufficiency);
    Assert.True(application.Findings.Single().Persistent);
    return Task.CompletedTask;
}

static Task StableCleanEvidenceNeedsNoAdapter()
{
    var application = Summary(Attempt(1), Attempt(2), Attempt(3))
        .Applications.Single();
    Assert.Equal(MatrixDecisionKind.NoAdapter, application.Decision.Kind);
    Assert.True(application.Decision.EvidenceSufficient);
    return Task.CompletedTask;
}

static Task ProductFailureRecommendsCorrection()
{
    var finding = Finding(
        EvaluationFindingCode.ProviderFailure,
        EvaluationFindingOrigin.AgentAccess,
        EvaluationFindingSeverity.Error);
    var application = Summary(
        Attempt(1, findings: [finding], recommendation: AdapterRecommendationKind.AgentAccessCorrection),
        Attempt(2, findings: [finding], recommendation: AdapterRecommendationKind.AgentAccessCorrection),
        Attempt(3, findings: [finding], recommendation: AdapterRecommendationKind.AgentAccessCorrection))
        .Applications.Single();
    Assert.Equal(MatrixEvidenceSufficiency.Sufficient, application.Sufficiency);
    Assert.Equal(MatrixDecisionKind.AgentAccessCorrection, application.Decision.Kind);
    return Task.CompletedTask;
}

static Task SemanticAdapterIsRanked()
{
    var finding = Finding(
        EvaluationFindingCode.CustomSurface,
        EvaluationFindingOrigin.Application,
        EvaluationFindingSeverity.Error);
    var application = Summary(
        Attempt(1, findings: [finding], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        Attempt(2, findings: [finding], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        Attempt(3, findings: [finding], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter))
        .Applications.Single();
    Assert.Equal(MatrixDecisionKind.ApplicationSemanticAdapter, application.Decision.Kind);
    return Task.CompletedTask;
}

static Task LegacyAdapterIsRanked()
{
    var finding = Finding(
        EvaluationFindingCode.UnknownRole,
        EvaluationFindingOrigin.Application,
        EvaluationFindingSeverity.Error);
    var application = Summary(
        Attempt(1, findings: [finding], recommendation: AdapterRecommendationKind.LegacyAccessibilityAdapter),
        Attempt(2, findings: [finding], recommendation: AdapterRecommendationKind.LegacyAccessibilityAdapter),
        Attempt(3, findings: [finding], recommendation: AdapterRecommendationKind.LegacyAccessibilityAdapter))
        .Applications.Single();
    Assert.Equal(MatrixDecisionKind.LegacyAccessibilityAdapter, application.Decision.Kind);
    return Task.CompletedTask;
}

static Task UnsupportedSurfaceIsRanked()
{
    var finding = Finding(
        EvaluationFindingCode.CustomSurface,
        EvaluationFindingOrigin.Application,
        EvaluationFindingSeverity.Error);
    var application = Summary(
        Attempt(1, findings: [finding], recommendation: AdapterRecommendationKind.UnsupportedSurface),
        Attempt(2, findings: [finding], recommendation: AdapterRecommendationKind.UnsupportedSurface),
        Attempt(3, findings: [finding], recommendation: AdapterRecommendationKind.UnsupportedSurface))
        .Applications.Single();
    Assert.Equal(MatrixDecisionKind.UnsupportedSurface, application.Decision.Kind);
    return Task.CompletedTask;
}

static Task IntermittentFindingIsTracked()
{
    var finding = Finding(
        EvaluationFindingCode.MissingAccessibleName,
        EvaluationFindingOrigin.Application,
        EvaluationFindingSeverity.Warning);
    var application = Summary(
        Attempt(1, findings: [finding]),
        Attempt(2),
        Attempt(3)).Applications.Single();
    var frequency = application.Findings.Single();
    Assert.True(frequency.Intermittent);
    Assert.False(frequency.Persistent);
    Assert.Equal(1, frequency.AttemptCount);
    return Task.CompletedTask;
}

static Task FindingOriginsRemainDistinct()
{
    var applicationFinding = Finding(
        EvaluationFindingCode.ProviderFailure,
        EvaluationFindingOrigin.Application,
        EvaluationFindingSeverity.Warning);
    var productFinding = Finding(
        EvaluationFindingCode.ProviderFailure,
        EvaluationFindingOrigin.AgentAccess,
        EvaluationFindingSeverity.Error);
    var application = Summary(
        Attempt(1, findings: [applicationFinding, productFinding], recommendation: AdapterRecommendationKind.AgentAccessCorrection),
        Attempt(2, findings: [productFinding], recommendation: AdapterRecommendationKind.AgentAccessCorrection),
        Attempt(3, findings: [applicationFinding, productFinding], recommendation: AdapterRecommendationKind.AgentAccessCorrection))
        .Applications.Single();
    Assert.Equal(2, application.Findings.Count);
    Assert.Equal(EvaluationFindingOrigin.AgentAccess, application.Findings[0].Origin);
    Assert.Equal(EvaluationFindingOrigin.Application, application.Findings[1].Origin);
    Assert.True(application.Findings[0].Persistent);
    Assert.True(application.Findings[1].Intermittent);
    return Task.CompletedTask;
}

static Task MatrixComparisonDetectsRegression()
{
    var baseline = Summary(
        Attempt(1, score: 95),
        Attempt(2, score: 95),
        Attempt(3, score: 95),
        matrixRunId: "baseline");
    var candidate = Summary(
        Attempt(1, score: 80, matrixRunId: "candidate"),
        Attempt(2, score: 80, matrixRunId: "candidate"),
        Attempt(3, score: 80, matrixRunId: "candidate"),
        matrixRunId: "candidate");
    var comparison = MatrixSummaryComparer.Compare(
        baseline,
        candidate,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Regression, comparison.Classification);
    return Task.CompletedTask;
}

static Task MatrixComparisonDetectsImprovement()
{
    var baseline = Summary(
        Attempt(1, score: 80),
        Attempt(2, score: 80),
        Attempt(3, score: 80),
        matrixRunId: "baseline");
    var candidate = Summary(
        Attempt(1, score: 90, matrixRunId: "candidate"),
        Attempt(2, score: 90, matrixRunId: "candidate"),
        Attempt(3, score: 90, matrixRunId: "candidate"),
        matrixRunId: "candidate");
    var comparison = MatrixSummaryComparer.Compare(
        baseline,
        candidate,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Improvement, comparison.Classification);
    return Task.CompletedTask;
}

static Task MatrixComparisonKeepsSmallMovementUnchanged()
{
    var baseline = Summary(
        Attempt(1, score: 90),
        Attempt(2, score: 90),
        Attempt(3, score: 90),
        matrixRunId: "baseline");
    var candidate = Summary(
        Attempt(1, score: 93, matrixRunId: "candidate"),
        Attempt(2, score: 93, matrixRunId: "candidate"),
        Attempt(3, score: 93, matrixRunId: "candidate"),
        matrixRunId: "candidate");
    var comparison = MatrixSummaryComparer.Compare(
        baseline,
        candidate,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Unchanged, comparison.Classification);
    return Task.CompletedTask;
}

static Task MatrixComparisonDetectsNewCriticalOrigin()
{
    var profile = DefaultMatrixSufficiencyProfile.Create() with
    {
        AllowCriticalFindings = true
    };
    var baselineAttempts = new[]
    {
        Attempt(1), Attempt(2), Attempt(3)
    };
    var critical = Finding(
        EvaluationFindingCode.ProviderFailure,
        EvaluationFindingOrigin.AgentAccess,
        EvaluationFindingSeverity.Critical);
    var candidateAttempts = new[]
    {
        Attempt(1, matrixRunId: "candidate", findings: [critical], recommendation: AdapterRecommendationKind.AgentAccessCorrection),
        Attempt(2, matrixRunId: "candidate", findings: [critical], recommendation: AdapterRecommendationKind.AgentAccessCorrection),
        Attempt(3, matrixRunId: "candidate", findings: [critical], recommendation: AdapterRecommendationKind.AgentAccessCorrection)
    };
    var baseline = MatrixSufficiencyEvaluator.Summarize(
        "baseline",
        DefaultPlan(),
        profile,
        DefaultEvaluationWeights.Create(),
        FixedMatrixRecipeCatalog.Create(),
        baselineAttempts.Select(value => value with { MatrixRunId = "baseline" }).ToArray());
    var candidate = MatrixSufficiencyEvaluator.Summarize(
        "candidate",
        DefaultPlan(),
        profile,
        DefaultEvaluationWeights.Create(),
        FixedMatrixRecipeCatalog.Create(),
        candidateAttempts);
    var comparison = MatrixSummaryComparer.Compare(
        baseline,
        candidate,
        profile,
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Regression, comparison.Classification);
    return Task.CompletedTask;
}

static Task MatrixComparisonClassifiesFindingMovement()
{
    var resolved = Finding(
        EvaluationFindingCode.MissingAccessibleName,
        EvaluationFindingOrigin.Application,
        EvaluationFindingSeverity.Warning);
    var added = Finding(
        EvaluationFindingCode.UnknownRole,
        EvaluationFindingOrigin.Application,
        EvaluationFindingSeverity.Warning);
    var baseline = Summary(
        Attempt(1, findings: [resolved], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        Attempt(2, findings: [resolved], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        Attempt(3, findings: [resolved], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        matrixRunId: "baseline");
    var candidate = Summary(
        Attempt(1, matrixRunId: "candidate", findings: [added], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        Attempt(2, matrixRunId: "candidate", findings: [added], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        Attempt(3, matrixRunId: "candidate", findings: [added], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        matrixRunId: "candidate");
    var comparison = MatrixSummaryComparer.Compare(
        baseline,
        candidate,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create());
    var application = comparison.Applications.Single();
    Assert.Equal(EvaluationFindingCode.UnknownRole, application.NewPersistentFindings.Single());
    Assert.Equal(EvaluationFindingCode.MissingAccessibleName, application.ResolvedPersistentFindings.Single());
    return Task.CompletedTask;
}

static Task MatrixComparisonRejectsFingerprintDrift()
{
    var baseline = Summary(
        Attempt(1), Attempt(2), Attempt(3), matrixRunId: "baseline");
    var candidate = Summary(
        Attempt(1, fingerprint: new string('c', 64), matrixRunId: "candidate"),
        Attempt(2, fingerprint: new string('c', 64), matrixRunId: "candidate"),
        Attempt(3, fingerprint: new string('c', 64), matrixRunId: "candidate"),
        matrixRunId: "candidate");
    var comparison = MatrixSummaryComparer.Compare(
        baseline,
        candidate,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.NotComparable, comparison.Classification);
    return Task.CompletedTask;
}

static Task MatrixComparisonRejectsApplicationSetDrift()
{
    var baseline = Summary(
        Attempt(1), Attempt(2), Attempt(3), matrixRunId: "baseline");
    var extraPlan = DefaultPlan() with
    {
        Applications =
        [
            new MatrixApplicationPlan("notepad-v1", "notepad"),
            DefaultPlan().Applications[0]
        ]
    };
    var candidateAttempts = new[]
    {
        Attempt(1, matrixRunId: "candidate"),
        Attempt(2, matrixRunId: "candidate"),
        Attempt(3, matrixRunId: "candidate"),
        Attempt(1, alias: "notepad", recipeId: "notepad-v1", matrixRunId: "candidate"),
        Attempt(2, alias: "notepad", recipeId: "notepad-v1", matrixRunId: "candidate"),
        Attempt(3, alias: "notepad", recipeId: "notepad-v1", matrixRunId: "candidate")
    };
    var candidate = MatrixSufficiencyEvaluator.Summarize(
        "candidate",
        extraPlan,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create(),
        FixedMatrixRecipeCatalog.Create(),
        candidateAttempts);
    var comparison = MatrixSummaryComparer.Compare(
        baseline,
        candidate,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.NotComparable, comparison.Classification);
    return Task.CompletedTask;
}

static Task MedianIsDeterministic()
{
    var application = Summary(
        Attempt(1, score: 90),
        Attempt(2, score: 91),
        Attempt(3, score: 92)).Applications.Single();
    Assert.Equal(91, application.Score.Median);
    return Task.CompletedTask;
}

static Task EvenMedianRoundsAwayFromZero()
{
    var application = SummaryMany(
        DefaultPlan() with { Applications = [DefaultPlan().Applications[0] with { MeasuredAttempts = 4 }] },
        Attempt(1, score: 90),
        Attempt(2, score: 90),
        Attempt(3, score: 91),
        Attempt(4, score: 91)).Applications.Single();
    Assert.Equal(91, application.Score.Median);
    return Task.CompletedTask;
}

static Task MaximumAttemptAggregationIsBounded()
{
    var plan = DefaultPlan() with
    {
        Applications = [DefaultPlan().Applications[0] with
        {
            WarmupAttempts = 0,
            MeasuredAttempts = AgentAccessMatrixVersion.MaximumAttemptsPerApplication,
            MaximumAttempts = AgentAccessMatrixVersion.MaximumAttemptsPerApplication
        }]
    };
    var attempts = Enumerable.Range(
            1,
            AgentAccessMatrixVersion.MaximumAttemptsPerApplication)
        .Select(number => Attempt(number, score: 100))
        .ToArray();
    var application = SummaryMany(plan, attempts).Applications.Single();
    Assert.Equal(AgentAccessMatrixVersion.MaximumAttemptsPerApplication,
        application.Score.Count);
    Assert.Equal(100, application.Score.Median);
    return Task.CompletedTask;
}

static Task AttemptLedgerRejectsTampering()
{
    var plan = DefaultPlan();
    var ledger = MatrixAttemptIntegrity.CreateLedger(
        "matrix-run",
        plan,
        DefaultMatrixSufficiencyProfile.Create(),
        [Attempt(1), Attempt(2), Attempt(3)]);
    var tampered = ledger with
    {
        Entries = [ledger.Entries[0] with
        {
            Attempt = ledger.Entries[0].Attempt with { DurationMs = 2_000 }
        }, .. ledger.Entries.Skip(1)]
    };
    Assert.Code("MATRIX_ATTEMPT_HASH_INVALID", () =>
        MatrixAttemptIntegrity.ValidateLedger(tampered, plan, DefaultMatrixSufficiencyProfile.Create()));
    return Task.CompletedTask;
}

static Task ResumeRejectsBindingConflict()
{
    var plan = DefaultPlan();
    var ledger = MatrixAttemptIntegrity.CreateLedger(
        "matrix-run",
        plan,
        DefaultMatrixSufficiencyProfile.Create(),
        [Attempt(1)]);
    var conflicting = plan with { SourceCommitSha = new string('c', 40) };
    Assert.Code("MATRIX_RESUME_BINDING_INVALID", () =>
        MatrixAttemptIntegrity.ValidateLedger(ledger, conflicting, DefaultMatrixSufficiencyProfile.Create()));
    return Task.CompletedTask;
}

static Task DuplicateAttemptIsRejected()
{
    Assert.Code("MATRIX_ATTEMPT_SCOPE_INVALID", () => SummaryMany(
        DefaultPlan(),
        Attempt(1),
        Attempt(1),
        Attempt(2)));
    return Task.CompletedTask;
}

static Task SummaryRejectsTampering()
{
    var attempts = new[] { Attempt(1), Attempt(2), Attempt(3) };
    var summary = SummaryMany(DefaultPlan(), attempts);
    var tamperedApplication = summary.Applications[0] with
    {
        Score = summary.Applications[0].Score with { Median = 99 }
    };
    var tampered = summary with { Applications = [tamperedApplication] };
    Assert.Code("MATRIX_SUMMARY_RECOMPUTATION_INVALID", () =>
        MatrixReportValidator.ValidateSummary(
            tampered,
            DefaultPlan(),
            DefaultMatrixSufficiencyProfile.Create(),
            DefaultEvaluationWeights.Create(),
            FixedMatrixRecipeCatalog.Create(),
            attempts));
    return Task.CompletedTask;
}

static Task RecommendationInstabilityPreventsSufficiency()
{
    var application = Summary(
        Attempt(1, recommendation: AdapterRecommendationKind.None),
        Attempt(2, recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter),
        Attempt(3, recommendation: AdapterRecommendationKind.None))
        .Applications.Single();
    Assert.Equal(MatrixEvidenceSufficiency.Insufficient, application.Sufficiency);
    return Task.CompletedTask;
}

static Task FallbackCandidateRequiresOwner()
{
    var finding = Finding(
        EvaluationFindingCode.SemanticAdapterExhausted,
        EvaluationFindingOrigin.Evidence,
        EvaluationFindingSeverity.Error);
    var application = Summary(
        Attempt(1, findings: [finding], recommendation: AdapterRecommendationKind.FallbackPerceptionCandidate),
        Attempt(2, findings: [finding], recommendation: AdapterRecommendationKind.FallbackPerceptionCandidate),
        Attempt(3, findings: [finding], recommendation: AdapterRecommendationKind.FallbackPerceptionCandidate))
        .Applications.Single();
    Assert.Equal(MatrixDecisionKind.FallbackPerceptionCandidate, application.Decision.Kind);
    Assert.True(application.Decision.RequiresOwnerDecision);
    return Task.CompletedTask;
}

static Task ExistingTargetsAreNeverOwned()
{
    var attempt = Attempt(1) with
    {
        AttachedToExisting = true,
        OwnedTarget = true
    };
    Assert.Code("MATRIX_ATTEMPT_INVALID", () =>
        MatrixValidators.ValidateAttempt(attempt));
    return Task.CompletedTask;
}

static Task ExistingAttachmentIsRejected()
{
    var attached = Attempt(1) with
    {
        AttachedToExisting = true,
        OwnedTarget = false
    };
    Assert.Code("MATRIX_ATTEMPT_SCOPE_INVALID", () => SummaryMany(
        DefaultPlan(),
        attached,
        Attempt(2),
        Attempt(3)));
    return Task.CompletedTask;
}

static Task BlockedCompletedLifecycleIsRejected()
{
    var invalid = BlockedAttempt(1) with
    {
        FinalStage = MatrixAttemptStage.Completed
    };
    Assert.Code("MATRIX_ATTEMPT_LIFECYCLE_INVALID", () =>
        MatrixValidators.ValidateAttempt(invalid));
    return Task.CompletedTask;
}

static MatrixRunSummary Summary(
    MatrixAttemptRecord first,
    MatrixAttemptRecord? second = null,
    MatrixAttemptRecord? third = null,
    string matrixRunId = "matrix-run")
{
    var attempts = new[] { first, second, third }
        .Where(value => value is not null)
        .Select(value => value! with { MatrixRunId = matrixRunId })
        .ToArray();
    return MatrixSufficiencyEvaluator.Summarize(
        matrixRunId,
        DefaultPlan(),
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create(),
        FixedMatrixRecipeCatalog.Create(),
        attempts);
}

static MatrixRunSummary SummaryMany(
    MatrixPlan plan,
    params MatrixAttemptRecord[] attempts) =>
    MatrixSufficiencyEvaluator.Summarize(
        "matrix-run",
        plan,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create(),
        FixedMatrixRecipeCatalog.Create(),
        attempts);

static MatrixAttemptRecord BlockedAttempt(int number) => new(
    AgentAccessMatrixVersion.Schema,
    "matrix-run",
    $"sample-target-blocked-{number}",
    "sample-target-v1",
    "sample-target",
    number,
    Warmup: false,
    MatrixAttemptStatus.Blocked,
    MatrixAttemptStage.Evaluation,
    DateTimeOffset.Parse($"2026-08-31T00:0{number}:00Z"),
    DateTimeOffset.Parse($"2026-08-31T00:0{number}:01Z"),
    AttachedToExisting: false,
    OwnedTarget: true,
    CleanupSucceeded: true,
    EvaluationRunId: null,
    Application: null,
    Recommendation: null,
    [MatrixFailureCode.EvaluationFailed],
    1_000);

static MatrixAttemptRecord AttemptWithDimensionPair(
    int number,
    int structureScore,
    int identityScore)
{
    var attempt = Attempt(number, score: 70);
    var dimensions = attempt.Application!.Dimensions.Select(value =>
        value.Dimension switch
        {
            AccessibilityDimension.Structure => value with
            {
                Score = structureScore,
                PassedUnits = structureScore
            },
            AccessibilityDimension.Identity => value with
            {
                Score = identityScore,
                PassedUnits = identityScore
            },
            _ => value
        }).ToArray();
    return attempt with
    {
        Application = attempt.Application with { Dimensions = dimensions }
    };
}

static MatrixAttemptRecord Attempt(
    int number,
    string alias = "sample-target",
    string recipeId = "sample-target-v1",
    string matrixRunId = "matrix-run",
    int score = 90,
    int coverage = 100,
    int confidence = 70,
    string? fingerprint = StableFingerprint,
    bool cleanupSucceeded = true,
    IReadOnlyList<EvaluationFinding>? findings = null,
    AdapterRecommendationKind recommendation = AdapterRecommendationKind.None)
{
    var application = Application(
        alias,
        score,
        coverage,
        confidence,
        fingerprint,
        findings ?? []);
    var findingCodes = application.Findings.Select(value => value.Code)
        .Distinct()
        .Order()
        .ToArray();
    var adapter = new AdapterRecommendation(
        EvaluationValidators.HashIdentity(
            alias,
            recommendation,
            string.Join(',', findingCodes)),
        alias,
        recommendation,
        recommendation == AdapterRecommendationKind.None ? 0 : 70,
        null,
        recommendation == AdapterRecommendationKind.FallbackPerceptionCandidate,
        findingCodes);
    return new MatrixAttemptRecord(
        AgentAccessMatrixVersion.Schema,
        matrixRunId,
        $"{alias}-attempt-{number}",
        recipeId,
        alias,
        number,
        Warmup: false,
        MatrixAttemptStatus.Evaluated,
        MatrixAttemptStage.Completed,
        DateTimeOffset.Parse($"2026-08-31T00:0{number}:00Z"),
        DateTimeOffset.Parse($"2026-08-31T00:0{number}:01Z"),
        AttachedToExisting: false,
        OwnedTarget: true,
        cleanupSucceeded,
        $"{alias}-evaluation-{number}",
        application,
        adapter,
        cleanupSucceeded ? [] : [MatrixFailureCode.CleanupFailed],
        1_000);
}

static ApplicationScorecard Application(
    string alias,
    int score,
    int coverage,
    int confidence,
    string? fingerprint,
    IReadOnlyList<EvaluationFinding> findings)
{
    var profile = DefaultEvaluationWeights.Create();
    var dimensions = profile.Dimensions
        .OrderBy(value => value.Dimension)
        .Select(value => new DimensionScorecard(
            value.Dimension,
            EvaluationStatus.Evaluated,
            score,
            coverage,
            confidence,
            value.Weight,
            100,
            score,
            "MATRIX_TEST_EVIDENCE"))
        .ToArray();
    return new ApplicationScorecard(
        AgentAccessEvaluationVersion.Schema,
        profile.ProfileId,
        alias,
        fingerprint,
        EvaluationCollectionStatus.Evaluated,
        "test-version",
        "test-environment",
        [],
        findings.Any(value => value.Severity == EvaluationFindingSeverity.Critical)
            ? EvaluationStatus.Blocked
            : EvaluationStatus.Evaluated,
        score,
        coverage,
        confidence,
        findings.Any(value => value.Severity == EvaluationFindingSeverity.Critical),
        [$"{alias}-scenario"],
        dimensions,
        findings.OrderByDescending(value => value.Severity)
            .ThenBy(value => value.Code)
            .ToArray());
}

static EvaluationFinding Finding(
    EvaluationFindingCode code,
    EvaluationFindingOrigin origin,
    EvaluationFindingSeverity severity) => new(
    EvaluationValidators.HashIdentity(
        "sample-target",
        "sample-target-scenario",
        code,
        origin,
        AccessibilityDimension.ProviderStability),
    code,
    severity,
    origin,
    AccessibilityDimension.ProviderStability,
    "sample-target",
    "sample-target-scenario",
    1,
    1,
    severity == EvaluationFindingSeverity.Critical);

static Task MatrixPlanContentDrift()
{
    var plan = DefaultPlan();
    var profile = DefaultMatrixSufficiencyProfile.Create();
    var ledger = MatrixAttemptIntegrity.CreateLedger("matrix-run", plan, profile, [Attempt(1)]);
    var application = plan.Applications.Single();
    var changes = new[]
    {
        plan with { Applications = [application with { WarmupAttempts = 0 }] },
        plan with { Applications = [application with { MeasuredAttempts = 4 }] },
        plan with { Applications = [application with { MaximumAttempts = 6 }] },
        plan with { Applications = [application with { PerAttemptTimeoutMs = 60_000 }] },
        plan with { Applications = [new MatrixApplicationPlan("notepad-v1", "notepad"), application] },
        plan with { SourceCommitSha = new string('d', 40) },
        plan with { SourcePackageId = "different-package" },
        plan with { CreatedAtUtc = plan.CreatedAtUtc.AddSeconds(1) }
    };
    foreach (var changed in changes)
        Assert.Code("MATRIX_RESUME_BINDING_INVALID", () => MatrixAttemptIntegrity.ReadAttempts(ledger, changed, profile));
    var formatted = EvaluationJson.Deserialize<MatrixPlan>(EvaluationJson.Serialize(plan, writeIndented: true));
    Assert.Equal(MatrixAttemptIntegrity.HashPlan(plan), MatrixAttemptIntegrity.HashPlan(formatted));
    Assert.Equal(MatrixAttemptIntegrity.HashPlan(plan), MatrixAttemptIntegrity.HashPlan(plan with
    { CreatedAtUtc = plan.CreatedAtUtc.ToOffset(TimeSpan.FromHours(3)) }));
    return Task.CompletedTask;
}

static Task ProfileContentDrift()
{
    var plan = DefaultPlan();
    var profile = DefaultMatrixSufficiencyProfile.Create();
    var ledger = MatrixAttemptIntegrity.CreateLedger("matrix-run", plan, profile, [Attempt(1)]);
    var changes = new[]
    {
        profile with { MinimumMeasuredAttempts = 4 }, profile with { MinimumEvaluatedAttempts = 3 },
        profile with { MinimumMedianCoverage = 61 }, profile with { MinimumConfidence = 41 },
        profile with { MaximumScoreRange = 14 }, profile with { MaximumDimensionRange = 19 },
        profile with { RequireStableFingerprint = false }, profile with { AllowCriticalFindings = true },
        profile with { MaximumCleanupFailures = 1 }
    };
    foreach (var changed in changes)
        Assert.Code("MATRIX_RESUME_BINDING_INVALID", () => MatrixAttemptIntegrity.ReadAttempts(ledger, plan, changed));
    Assert.Equal(MatrixAttemptIntegrity.HashProfile(profile), MatrixAttemptIntegrity.HashProfile(
        EvaluationJson.Deserialize<MatrixSufficiencyProfile>(EvaluationJson.Serialize(profile, writeIndented: true))));
    return Task.CompletedTask;
}

static Task CompareRecomputesLedgers()
{
    var plan = DefaultPlan();
    var profile = DefaultMatrixSufficiencyProfile.Create();
    var attempts = new[] { Attempt(1), Attempt(2), Attempt(3) };
    var ledger = MatrixAttemptIntegrity.CreateLedger("matrix-run", plan, profile, attempts);
    var summary = SummaryMany(plan, attempts);
    MatrixComparison Compare(MatrixAttemptLedger leftLedger, MatrixRunSummary left, MatrixRunSummary right) =>
        MatrixSummaryComparer.CompareEvidence(plan, profile, leftLedger, left,
            plan, profile, ledger, right, DefaultEvaluationWeights.Create());
    Assert.Equal(ScoreComparisonKind.Unchanged, Compare(ledger, summary, summary).Classification);
    var tampered = summary with
    {
        Applications = [summary.Applications[0] with
        { Decision = summary.Applications[0].Decision with { Priority = 99 } }]
    };
    Assert.Code("MATRIX_SUMMARY_RECOMPUTATION_INVALID", () => Compare(ledger, tampered, summary));
    Assert.Code("MATRIX_SUMMARY_RECOMPUTATION_INVALID", () => Compare(ledger, summary, tampered));
    Assert.Code("MATRIX_SUMMARY_RECOMPUTATION_INVALID", () => Compare(ledger with
    { Entries = ledger.Entries.Take(2).ToArray() }, summary, summary));
    Assert.Code("MATRIX_ATTEMPT_HASH_INVALID", () => Compare(ledger with
    { Entries = [ledger.Entries[0] with { AttemptHash = new string('f', 64) }, .. ledger.Entries.Skip(1)] }, summary, summary));
    Assert.Code("MATRIX_COMPARISON_RUN_MISMATCH", () => Compare(ledger, summary with { MatrixRunId = "other-run" }, summary));
    return Task.CompletedTask;
}

static Task DimensionRegression()
{
    var baseline = SummaryMany(DefaultPlan(), Enumerable.Range(1, 3).Select(n => AttemptWithDimensionPair(n, 70, 70)).ToArray());
    var candidate = SummaryMany(DefaultPlan(), Enumerable.Range(1, 3).Select(n => AttemptWithDimensionPair(n, 50, 90)).ToArray());
    var comparison = MatrixSummaryComparer.Compare(baseline, candidate,
        DefaultMatrixSufficiencyProfile.Create(), DefaultEvaluationWeights.Create());
    Assert.Equal(0, comparison.Applications.Single().MedianScoreDelta);
    Assert.Equal(ScoreComparisonKind.Regression, comparison.Classification);
    var dimension = comparison.Applications.Single().Dimensions.Single(value => value.Dimension == AccessibilityDimension.Structure);
    Assert.Equal(-20, dimension.MedianScoreDelta);
    Assert.Equal(ScoreComparisonKind.Regression, dimension.Classification);
    Assert.True(comparison.Applications.Single().Dimensions.Select(value => value.Dimension)
        .SequenceEqual(Enum.GetValues<AccessibilityDimension>().Order()));
    return Task.CompletedTask;
}

static Task OriginRegression()
{
    var applicationFinding = Finding(EvaluationFindingCode.ProviderFailure,
        EvaluationFindingOrigin.Application, EvaluationFindingSeverity.Error);
    var productFinding = Finding(EvaluationFindingCode.ProviderFailure,
        EvaluationFindingOrigin.AgentAccess, EvaluationFindingSeverity.Error);
    var baseline = SummaryMany(DefaultPlan(), Enumerable.Range(1, 3).Select(n => Attempt(n,
        findings: [applicationFinding], recommendation: AdapterRecommendationKind.ApplicationSemanticAdapter)).ToArray());
    var candidate = SummaryMany(DefaultPlan(), Enumerable.Range(1, 3).Select(n => Attempt(n,
        findings: [productFinding], recommendation: AdapterRecommendationKind.AgentAccessCorrection)).ToArray());
    var comparison = MatrixSummaryComparer.Compare(baseline, candidate,
        DefaultMatrixSufficiencyProfile.Create(), DefaultEvaluationWeights.Create());
    Assert.Equal(0, comparison.Applications.Single().MedianScoreDelta);
    Assert.Equal(ScoreComparisonKind.Regression, comparison.Classification);
    Assert.Equal(EvaluationFindingOrigin.AgentAccess, comparison.Applications.Single().NewFindingIdentities.Single().Origin);
    Assert.Equal(EvaluationFindingOrigin.Application, comparison.Applications.Single().ResolvedFindingIdentities.Single().Origin);
    return Task.CompletedTask;
}

static Task DeterministicRetrySemantics()
{
    var application = DefaultPlan().Applications.Single();
    MatrixAttemptRecord Transient(int number) => BlockedAttempt(number) with
    {
        FinalStage = MatrixAttemptStage.Activation,
        OwnedTarget = false,
        Failures = [MatrixFailureCode.ActivationTimedOut]
    };
    var attempts = new List<MatrixAttemptRecord> { Transient(1), Attempt(2), Attempt(3) };
    Assert.True(MatrixRetryPolicy.ShouldRunNext(application, attempts));
    attempts.Add(Transient(4));
    Assert.True(MatrixRetryPolicy.ShouldRunNext(application, attempts));
    attempts.Add(Transient(5));
    Assert.False(MatrixRetryPolicy.ShouldRunNext(application, attempts));
    MatrixRetryPolicy.ValidateHistory(application, attempts);
    Assert.True(MatrixRetryPolicy.ShouldRunNext(application, attempts.Take(3).ToArray()));
    Assert.False(MatrixRetryPolicy.ShouldRunNext(application, [Attempt(1), Attempt(2), Attempt(3)]));
    Assert.False(MatrixRetryPolicy.ShouldRunNext(application, [BlockedAttempt(1), Attempt(2), Attempt(3)]));
    Assert.False(MatrixRetryPolicy.IsRetryable(Transient(1) with { CleanupSucceeded = false }));
    Assert.False(MatrixRetryPolicy.IsRetryable(Transient(1) with { Warmup = true }));
    Assert.Code("MATRIX_RETRY_HISTORY_INVALID", () => MatrixRetryPolicy.ValidateHistory(application,
        [Attempt(1), Attempt(2), Attempt(3), Attempt(4)]));
    return Task.CompletedTask;
}

static void WriteMatrixExamples()
{
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root is not null && !File.Exists(Path.Combine(root.FullName, "AgentAccess.sln"))) root = root.Parent;
    if (root is null) throw new InvalidOperationException("EXAMPLE_ROOT_UNAVAILABLE");
    var directory = Path.Combine(root.FullName, "examples");
    var plan = DefaultPlan();
    var profile = DefaultMatrixSufficiencyProfile.Create();
    var attempts = new[] { Attempt(1), Attempt(2), Attempt(3) };
    var ledger = MatrixAttemptIntegrity.CreateLedger("matrix-run", plan, profile, attempts);
    var summary = SummaryMany(plan, attempts);
    var comparison = MatrixSummaryComparer.CompareEvidence(plan, profile, ledger, summary,
        plan, profile, ledger, summary, DefaultEvaluationWeights.Create());
    void Write<T>(string name, T value) => File.WriteAllBytes(Path.Combine(directory, name), EvaluationJson.Serialize(value, true));
    Write("matrix-plan.json", plan);
    Write("matrix-sufficiency-profile.json", profile);
    Write("matrix-attempt.json", attempts[0]);
    Write("matrix-ledger.json", ledger);
    Write("matrix-application-summary.json", summary.Applications[0]);
    Write("matrix-run-summary.json", summary);
    Write("matrix-comparison.json", comparison);
    Console.WriteLine("PASS seven canonical matrix example fixtures generated");
}

static MatrixPlan DefaultPlan() => new(
    AgentAccessMatrixVersion.Schema,
    "private-v0.9-matrix",
    new string('a', 40),
    null,
    AgentAccessEvaluationVersion.Schema,
    "agentaccess-semantic-score-1",
    AgentAccessMatrixVersion.RecipeCatalog,
    DefaultMatrixSufficiencyProfile.ProfileId,
    DateTimeOffset.Parse("2026-08-31T00:00:00Z"),
    [new MatrixApplicationPlan("sample-target-v1", "sample-target")]);

internal sealed record TestCase(string Name, Func<Task> Run);

internal static class Assert
{
    public static void True(bool value, string? message = null)
    {
        if (!value) throw new InvalidOperationException(message ?? "Expected true.");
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
        catch (MatrixContractException ex)
        {
            Equal(code, ex.ErrorCode);
        }
    }


    public static void EvaluationCode(string code, Action action)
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
