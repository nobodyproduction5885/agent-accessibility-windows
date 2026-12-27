using System.Diagnostics;
using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;
using AgentAccess.Evaluation.Matrix;
using AgentAccess.Evaluation.Matrix.Windows;

internal static partial class ExternalRuntimeAcceptance
{
    private static async Task RunProtectedExactMatrixTargetAsync(AcceptancePaths paths, string root,
        string sourceSha, IReadOnlyDictionary<string, string> environment)
    {
        var previous = environment.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var activation = await new FixedMatrixTargetActivator().ActivateAsync(MatrixApplicationTarget.SampleTarget);
        var session = activation.Session ?? throw new InvalidOperationException("MATRIX_EXACT_ACTIVATION_FAILED");
        Process? concurrent = null;
        try
        {
            concurrent = StartProcess(paths.SampleTarget, root);
            var unrelated = await WaitForWindowAsync(concurrent);
            Require(unrelated != session.TargetBinding.Handle.ToInt64());
            foreach (var entry in environment) Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            var plan = new EvaluationPlan(AgentAccessEvaluationVersion.Schema, "exact-protected-plan",
                DefaultEvaluationWeights.Create().ProfileId, sourceSha, null, DateTimeOffset.UtcNow,
                new EvaluationPrivacyPolicy(), [new EvaluationScenarioPlan("exact-protected-scenario", "sample-target",
                    null, ScenarioMutationPolicy.SampleTargetOnly, Enum.GetValues<AccessibilityDimension>(),
                    MaximumElements: 1_200, MaximumDurationMs: 60_000)]);
            // The actual protected evaluator must capture the selected target while two
            // indistinguishable aliases exist. Its returned snapshot checks exact PID/HWND.
            var evidence = await EvaluationLiveRunner.RunAsync(plan, "exact-protected-run", default, session.TargetBinding);
            Require(evidence.Scenarios.Single().CollectionStatus == EvaluationCollectionStatus.Evaluated);
            Require(await session.CleanupAsync());
            Require(!concurrent.HasExited && concurrent.MainWindowHandle.ToInt64() == unrelated);
            var rejected = false;
            try { session.TargetBinding.Validate(); }
            catch (MatrixContractException) { rejected = true; }
            Require(rejected);
            Console.WriteLine("PASS protected exact matrix target: concurrent alias preserved, exact capture verified, stale binding rejected");
        }
        finally
        {
            foreach (var entry in previous) Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            await session.CleanupAsync();
            await StopProcessAsync(concurrent);
        }
    }

    private static async Task CheckMatrixOfflineBoundariesAsync(AcceptancePaths paths, string root,
        MatrixPlan plan, MatrixSufficiencyProfile profile, MatrixAttemptLedger ledger, MatrixRunSummary summary,
        string planPath, string profilePath, string ledgerPath, string summaryPath, string runId,
        Dictionary<string, string> environment)
    {
        var comparisonPath = Path.Combine(root, "matrix-comparison.json");
        string[] Compare(string leftSummary, string rightSummary) => ["matrix-compare", planPath, profilePath,
            ledgerPath, leftSummary, planPath, profilePath, ledgerPath, rightSummary, comparisonPath];
        var comparison = await RunToolAsync(paths.EvaluationCli, root, Compare(summaryPath, summaryPath), null, TimeSpan.FromMinutes(1));
        Require(comparison.ExitCode is 0 or 1 && comparison.StandardOutput.Contains("MATRIX_COMPARE_OK", StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(comparison.StandardError));
        var bytes = await ReadBoundedResultAsync(comparisonPath);
        RequirePrivacySafeDefaultOutput(bytes, root);
        var expected = MatrixSummaryComparer.CompareEvidence(plan, profile, ledger, summary, plan, profile, ledger, summary,
            DefaultEvaluationWeights.Create());
        Require(bytes.AsSpan().SequenceEqual(EvaluationJson.Serialize(expected, writeIndented: true)));
        File.Delete(comparisonPath);
        var originalLedger = await File.ReadAllBytesAsync(ledgerPath);
        var originalSummary = await File.ReadAllBytesAsync(summaryPath);
        foreach (var drift in new[] { "plan", "profile" })
        {
            var changedPlan = plan with { Applications = plan.Applications.Select(value => value with { PerAttemptTimeoutMs = 60_000 }).ToArray() };
            await File.WriteAllBytesAsync(planPath, EvaluationJson.Serialize(drift == "plan" ? changedPlan : plan, writeIndented: true));
            await File.WriteAllBytesAsync(profilePath, EvaluationJson.Serialize(drift == "profile"
                ? profile with { MinimumMedianCoverage = 61 } : profile, writeIndented: true));
            foreach (var command in new[] { "matrix-resume", "matrix-aggregate", "matrix-compare" })
            {
                var arguments = command == "matrix-compare" ? Compare(summaryPath, summaryPath)
                    : new[] { command, planPath, profilePath, runId, ledgerPath, summaryPath };
                var result = await RunToolAsync(paths.EvaluationCli, root, arguments, environment, TimeSpan.FromMinutes(1));
                Require(result.ExitCode != 0 && result.StandardError.Contains("MATRIX_RESUME_BINDING_INVALID", StringComparison.Ordinal));
                var retainedLedger = await File.ReadAllBytesAsync(ledgerPath);
                var retainedSummary = await File.ReadAllBytesAsync(summaryPath);
                Require(originalLedger.AsSpan().SequenceEqual(retainedLedger));
                Require(originalSummary.AsSpan().SequenceEqual(retainedSummary));
                Require(!File.Exists(comparisonPath));
            }
        }
        await File.WriteAllBytesAsync(planPath, EvaluationJson.Serialize(plan, writeIndented: true));
        await File.WriteAllBytesAsync(profilePath, EvaluationJson.Serialize(profile, writeIndented: true));
        var tamperedPath = Path.Combine(root, "matrix-tampered-summary.json");
        var tampered = summary with
        {
            Applications = summary.Applications.Select(value => value.ApplicationAlias == "sample-target"
            ? value with { Decision = value.Decision with { Priority = 99 } } : value).ToArray()
        };
        await File.WriteAllBytesAsync(tamperedPath, EvaluationJson.Serialize(tampered, writeIndented: true));
        foreach (var arguments in new[] { Compare(tamperedPath, summaryPath), Compare(summaryPath, tamperedPath) })
        {
            var result = await RunToolAsync(paths.EvaluationCli, root, arguments, null, TimeSpan.FromMinutes(1));
            Require(result.ExitCode != 0 && result.StandardError.Contains("MATRIX_SUMMARY_RECOMPUTATION_INVALID", StringComparison.Ordinal));
            Require(!File.Exists(comparisonPath));
        }
        Console.WriteLine("PASS matrix offline acceptance: aggregate/resume stable, compare recomputed, six plan/profile drift paths and both summary tamper paths rejected");
    }
}
