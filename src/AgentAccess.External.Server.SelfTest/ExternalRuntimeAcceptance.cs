using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Credentials;
using AgentAccess.Credentials.Windows;
using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;
using AgentAccess.Evaluation.Matrix;
using AgentAccess.External.Client;
using AgentAccess.External.Protocol;
using AgentAccess.Installation.Contracts;
using AgentAccess.Windows;

internal static partial class ExternalRuntimeAcceptance
{
    private static readonly TimeSpan ProcessTimeout =
        TimeSpan.FromSeconds(30);

    public static async Task<int> RunAsync()
    {
        var failures = new List<string>();
        var temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            $"agentaccess-v05-runtime-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryRoot);
        Process? sample = null;
        Process? secureApi = null;
        var credentialVault = new WindowsCredentialVault();
        string? evaluationCredentialTarget = null;
        try
        {
            var paths = AcceptancePaths.Resolve();
            var processBaseline = RelevantProcessIds(paths);
            var storePath = Path.Combine(temporaryRoot, "authorization.json");
            var auditPath = Path.Combine(temporaryRoot, "audit.jsonl");
            var service = new AgentAccessAuthorizationService(
                new JsonAuthorizationStore(storePath));
            var externalCredential = service.BootstrapOwner(
                "External runtime acceptance");
            var mcpCredential = service.CreateClient(
                new CreateAgentAccessClientRequest(
                    "MCP runtime acceptance",
                    new AgentAccessClientLimits(600, 8)));
            var evaluationCredential = service.CreateClient(
                new CreateAgentAccessClientRequest(
                    "Evaluation runtime acceptance",
                    new AgentAccessClientLimits(600, 8)));
            var mcpGrant = service.CreateGrant(
                new CreateAgentAccessGrantRequest(
                    mcpCredential.ClientId,
                    AuthorizationEffect.Allow,
                    AgentAccessCapability.All,
                    new AgentAccessScope(),
                    ApprovalRequirement.None));
            _ = service.CreateGrant(
                new CreateAgentAccessGrantRequest(
                    evaluationCredential.ClientId,
                    AuthorizationEffect.Allow,
                    AgentAccessCapability.All,
                    new AgentAccessScope(),
                    ApprovalRequirement.None));
            var sid = CurrentUserSid();
            var externalBinding = service.CreateWindowsIdentityBinding(
                new CreateAgentAccessWindowsIdentityBindingRequest(
                    externalCredential.ClientId,
                    sid,
                    paths.SelfTest,
                    Sha256(paths.SelfTest)));
            var mcpBinding = service.CreateWindowsIdentityBinding(
                new CreateAgentAccessWindowsIdentityBindingRequest(
                    mcpCredential.ClientId,
                    sid,
                    paths.Mcp,
                    Sha256(paths.Mcp)));
            _ = service.CreateWindowsIdentityBinding(
                new CreateAgentAccessWindowsIdentityBindingRequest(
                    evaluationCredential.ClientId,
                    sid,
                    paths.EvaluationCli,
                    Sha256(paths.EvaluationCli)));
            _ = service.CreateWindowsIdentityBinding(
                new CreateAgentAccessWindowsIdentityBindingRequest(
                    evaluationCredential.ClientId, sid, paths.SelfTest, Sha256(paths.SelfTest)));
            evaluationCredentialTarget = AgentAccessCredentialTargetPolicy
                .TargetForClient(evaluationCredential.ClientId);
            var evaluationSecret = Encoding.UTF8.GetBytes(
                evaluationCredential.Secret);
            try
            {
                await credentialVault.WriteAsync(
                    new CredentialDescriptor(
                        evaluationCredentialTarget,
                        evaluationCredential.ClientId,
                        "AgentAccess evaluation runtime acceptance",
                        DateTimeOffset.UtcNow),
                    evaluationSecret);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(evaluationSecret);
            }

            sample = StartProcess(paths.SampleTarget, temporaryRoot);
            var targetHandle = await WaitForWindowAsync(sample);
            var port = FindLoopbackPort();
            var pipeName = $"agentaccess-v05-{Guid.NewGuid():N}";
            var secureEnvironment = new Dictionary<string, string>
            {
                ["AGENTACCESS_SECURE_URLS"] =
                    $"http://127.0.0.1:{port}",
                ["AGENTACCESS_AUTH_STORE"] = storePath,
                ["AGENTACCESS_AUDIT_PATH"] = auditPath,
                ["AGENTACCESS_SECURE_ENABLE_ACTIONS"] = "1",
                ["AGENTACCESS_EXTERNAL_PIPE_ENABLED"] = "1",
                ["AGENTACCESS_EXTERNAL_PIPE_NAME"] = pipeName,
                ["AGENTACCESS_EXTERNAL_ENABLE_ACTIONS"] = "1",
                ["AGENTACCESS_EXTERNAL_MAX_CONNECTIONS"] = "4",
                ["AGENTACCESS_EXTERNAL_MAX_CONNECTIONS_PER_CLIENT"] = "2",
                ["AGENTACCESS_EXTERNAL_MAX_REQUESTS_PER_CONNECTION"] = "32",
                ["AGENTACCESS_EXTERNAL_IDLE_TIMEOUT_SECONDS"] = "10",
                ["AGENTACCESS_EXTERNAL_CONNECTION_LIFETIME_SECONDS"] = "120",
                ["DOTNET_ENVIRONMENT"] = "Production",
                ["ASPNETCORE_ENVIRONMENT"] = "Production"
            };
            secureApi = StartProcess(
                paths.SecureApi,
                temporaryRoot,
                secureEnvironment);
            await WaitForHealthAsync(port, secureApi);

            await RunExternalJourneyAsync(
                pipeName,
                paths.SecureApi,
                externalCredential,
                service,
                externalBinding,
                sid,
                targetHandle,
                port);
            await RunEvaluationJourneyAsync(
                paths,
                temporaryRoot,
                pipeName,
                evaluationCredential,
                evaluationCredentialTarget,
                auditPath);
            Console.WriteLine(
                "PASS live evaluation protected-client matrix, SampleTarget mutation, offline score, atomic output, and privacy-safe summary");
            await WaitForExternalConnectionsToDrainAsync(
                port,
                secureApi);
            await RunConnectionPressureAsync(
                pipeName,
                paths.SecureApi,
                externalCredential);
            await WaitForExternalConnectionsToDrainAsync(
                port,
                secureApi);
            Console.WriteLine(
                "PASS live external identity, fixed routes, observation, action replay, revision and binding loss, connection pressure, request count, and idle cleanup");

            secureApi = await RunMcpJourneyAsync(
                paths,
                temporaryRoot,
                pipeName,
                mcpCredential,
                service,
                mcpGrant,
                mcpBinding,
                sid,
                targetHandle,
                secureApi,
                port,
                secureEnvironment);
            Console.WriteLine(
                "PASS official MCP stdio initialize, exact inventory, semantic routes, mutation, cancellation, gateway loss, revision loss, identity loss, and stdin close");

            await StopProcessAsync(secureApi);
            secureApi = null;
            await RunBackgroundProtectedAcceptanceAsync(paths, temporaryRoot, targetHandle);
            await StopProcessAsync(sample);
            sample = null;
            // Background acceptance uses isolated fault hosts while the original target lives.
            // Restore the healthy protected host for the matrix's independently owned targets.
            secureApi = StartProcess(
                paths.SecureApi,
                temporaryRoot,
                secureEnvironment);
            await WaitForHealthAsync(port, secureApi);
            await RunReproducibleMatrixJourneyAsync(
                paths,
                temporaryRoot,
                pipeName,
                evaluationCredential,
                evaluationCredentialTarget);
            await credentialVault.DeleteAsync(evaluationCredentialTarget);
            using (var remainingEvaluationCredential =
                await credentialVault.ReadAsync(evaluationCredentialTarget))
            {
                Require(remainingEvaluationCredential is null);
            }
            evaluationCredentialTarget = null;
            Console.WriteLine(
                "PASS reproducible matrix fixed activation, protected evaluation, resume integrity, privacy, and credential cleanup");

            await StopProcessAsync(secureApi);
            secureApi = null;
            await AssertNoNewOwnedProcessAsync(
                paths,
                processBaseline);
            Console.WriteLine(
                "External, evaluation, MCP, protected background, and reproducible matrix runtime acceptance: 5/5 journeys passed");
        }
        catch (Exception ex)
        {
            failures.Add(ex.GetType().Name);
            Console.Error.WriteLine(
                $"FAIL external runtime acceptance: {BoundedMessage(ex)}");
        }
        finally
        {
            if (evaluationCredentialTarget is not null)
            {
                try
                {
                    await credentialVault.DeleteAsync(
                        evaluationCredentialTarget);
                }
                catch
                {
                    // The exact randomized acceptance target is the only cleanup authority.
                }
            }
            await StopProcessAsync(secureApi);
            await StopProcessAsync(sample);
            try
            {
                var cleanupAttempts = await DeleteTemporaryEvidenceAsync(temporaryRoot);
                Console.WriteLine(
                    $"PASS external runtime acceptance: temporary evidence cleanup; attempts={cleanupAttempts}");
            }
            catch (Exception cleanupError)
            {
                failures.Add("ACCEPTANCE_TEMP_CLEANUP_FAILED");
                Console.Error.WriteLine(
                    "FAIL external runtime acceptance: temporary evidence cleanup failed; "
                    + $"type={cleanupError.GetType().Name}; "
                    + $"hresult=0x{unchecked((uint)cleanupError.HResult):X8}; "
                    + $"rootPresent={Directory.Exists(temporaryRoot)}");
            }
        }

        return failures.Count == 0 ? 0 : 1;
    }

    private static async Task RunReproducibleMatrixJourneyAsync(
        AcceptancePaths paths,
        string temporaryRoot,
        string pipeName,
        AgentAccessIssuedCredential credential,
        string credentialTarget)
    {
        var sourceSha = await ReadSourceShaAsync(paths.Root);
        var recipes = FixedMatrixRecipeCatalog.Create();
        var plan = new MatrixPlan(
            AgentAccessMatrixVersion.Schema,
            "private-v0.9-runtime-matrix",
            sourceSha,
            SourcePackageId: null,
            AgentAccessEvaluationVersion.Schema,
            DefaultEvaluationWeights.Create().ProfileId,
            AgentAccessMatrixVersion.RecipeCatalog,
            DefaultMatrixSufficiencyProfile.ProfileId,
            DateTimeOffset.UtcNow,
            recipes.OrderBy(value => value.ApplicationAlias, StringComparer.Ordinal)
                .Select(value => new MatrixApplicationPlan(
                    value.RecipeId,
                    value.ApplicationAlias,
                    WarmupAttempts: 1,
                    MeasuredAttempts: 3,
                    MaximumAttempts: 3,
                    PerAttemptTimeoutMs: 120_000))
                .ToArray());
        MatrixValidators.ValidatePlan(plan, recipes);
        var profile = DefaultMatrixSufficiencyProfile.Create();
        MatrixValidators.ValidateSufficiencyProfile(profile);

        var planPath = Path.Combine(temporaryRoot, "matrix-plan.json");
        var profilePath = Path.Combine(temporaryRoot, "matrix-profile.json");
        var ledgerPath = Path.Combine(temporaryRoot, "matrix-attempts.json");
        var summaryPath = Path.Combine(temporaryRoot, "matrix-summary.json");
        var markdownPath = Path.Combine(temporaryRoot, "matrix-summary.md");
        var aggregatePath = Path.Combine(temporaryRoot, "matrix-aggregate.json");
        await File.WriteAllBytesAsync(
            planPath,
            EvaluationJson.Serialize(plan, writeIndented: true));
        await File.WriteAllBytesAsync(
            profilePath,
            EvaluationJson.Serialize(profile, writeIndented: true));
        var environment = new Dictionary<string, string>
        {
            ["AGENTACCESS_EVALUATION_SOURCE_SHA"] = sourceSha,
            ["AGENTACCESS_EVALUATION_PIPE_NAME"] = pipeName,
            ["AGENTACCESS_EVALUATION_CLIENT_ID"] = credential.ClientId,
            ["AGENTACCESS_EVALUATION_CREDENTIAL_TARGET"] = credentialTarget,
            ["AGENTACCESS_EVALUATION_SERVER_EXECUTABLE"] = paths.SecureApi,
            ["AGENTACCESS_EVALUATION_SERVER_SHA256"] = Sha256(paths.SecureApi),
            ["AGENTACCESS_EVALUATION_REQUEST_TIMEOUT_SECONDS"] = "30"
        };

        await RunProtectedExactMatrixTargetAsync(paths, temporaryRoot, sourceSha, environment);

        var validate = await RunToolAsync(
            paths.EvaluationCli,
            temporaryRoot,
            ["matrix-validate", planPath, profilePath],
            environment,
            TimeSpan.FromMinutes(1));
        Require(validate.ExitCode == 0);
        Require(validate.StandardOutput.Contains(
            "MATRIX_VALIDATE_OK",
            StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(validate.StandardError));

        const string matrixRunId = "private-v0.9-runtime-matrix-run";
        var run = await RunToolAsync(
            paths.EvaluationCli,
            temporaryRoot,
            [
                "matrix-run",
                planPath,
                profilePath,
                matrixRunId,
                ledgerPath,
                summaryPath,
                markdownPath
            ],
            environment,
            TimeSpan.FromMinutes(20));
        Require(run.ExitCode == 0);
        Require(run.StandardOutput.Contains(
            "MATRIX_RUN_OK",
            StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(run.StandardError));

        var ledgerBytes = await ReadBoundedResultAsync(ledgerPath);
        var summaryBytes = await ReadBoundedResultAsync(summaryPath);
        var markdownBytes = await ReadBoundedResultAsync(markdownPath);
        RequirePrivacySafeDefaultOutput(ledgerBytes, temporaryRoot);
        RequirePrivacySafeDefaultOutput(summaryBytes, temporaryRoot);
        RequirePrivacySafeDefaultOutput(markdownBytes, temporaryRoot);
        var ledger = EvaluationJson.Deserialize<MatrixAttemptLedger>(ledgerBytes);
        var attempts = MatrixAttemptIntegrity.ReadAttempts(ledger, plan, profile);
        var summary = EvaluationJson.Deserialize<MatrixRunSummary>(summaryBytes);
        MatrixReportValidator.ValidateSummary(
            summary,
            plan,
            profile,
            DefaultEvaluationWeights.Create(),
            recipes,
            attempts);
        Require(attempts.Count == recipes.Count * 4);
        foreach (var application in summary.Applications)
        {
            Require(application.WarmupAttempts == 1);
            Require(application.MeasuredAttempts == 3);
            var applicationAttempts = attempts.Where(value =>
                    value.ApplicationAlias == application.ApplicationAlias)
                .ToArray();
            var warmup = applicationAttempts.Single(value => value.Warmup);
            if (warmup.Status == MatrixAttemptStatus.Evaluated)
            {
                Require(applicationAttempts.Count(value =>
                    !value.Warmup
                    && value.Status == MatrixAttemptStatus.Evaluated) == 3);
            }
            Require(applicationAttempts.Where(value =>
                    value.ApplicationAlias != "sample-target")
                .All(value => !value.OwnedTarget
                    || recipes.Single(recipe =>
                        recipe.ApplicationAlias == value.ApplicationAlias)
                        .AllowMutation == false));
            Console.WriteLine(
                $"MATRIX_RESULT alias={application.ApplicationAlias} "
                + $"sufficiency={application.Sufficiency} "
                + $"evaluated={application.EvaluatedAttempts} "
                + $"blocked={application.BlockedAttempts} "
                + $"failed={application.FailedAttempts} "
                + $"score={application.Score.Median?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not-evaluated"} "
                + $"coverage={application.Coverage.Median?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not-evaluated"} "
                + $"confidence={application.Confidence.Minimum?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not-evaluated"} "
                + $"decision={application.Decision.Kind} "
                + $"priority={application.Decision.Priority} "
                + $"owner={application.Decision.RequiresOwnerDecision}");
            foreach (var finding in application.Findings)
            {
                Console.WriteLine(
                    $"MATRIX_FINDING alias={application.ApplicationAlias} "
                    + $"code={finding.Code} origin={finding.Origin} "
                    + $"severity={finding.MaximumSeverity} "
                    + $"attempts={finding.AttemptCount}/{finding.EvaluatedAttemptCount} "
                    + $"persistent={finding.Persistent}");
            }
            foreach (var failure in application.Failures)
            {
                Console.WriteLine(
                    $"MATRIX_FAILURE alias={application.ApplicationAlias} "
                    + $"code={failure}");
            }
        }
        var sample = summary.Applications.Single(value =>
            value.ApplicationAlias == "sample-target");
        Require(sample.EvaluatedAttempts == 3);
        Require(sample.FingerprintStable);

        var aggregate = await RunToolAsync(
            paths.EvaluationCli,
            temporaryRoot,
            [
                "matrix-aggregate",
                planPath,
                profilePath,
                matrixRunId,
                ledgerPath,
                aggregatePath
            ],
            environment: null,
            TimeSpan.FromMinutes(1));
        Require(aggregate.ExitCode == 0);
        Require(aggregate.StandardOutput.Contains(
            "MATRIX_AGGREGATE_OK",
            StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(aggregate.StandardError));
        var aggregateBytes = await ReadBoundedResultAsync(aggregatePath);
        RequirePrivacySafeDefaultOutput(aggregateBytes, temporaryRoot);
        Require(summaryBytes.AsSpan().SequenceEqual(aggregateBytes));

        var resume = await RunToolAsync(
            paths.EvaluationCli,
            temporaryRoot,
            [
                "matrix-resume",
                planPath,
                profilePath,
                matrixRunId,
                ledgerPath,
                summaryPath,
                markdownPath
            ],
            environment,
            TimeSpan.FromMinutes(1));
        Require(resume.ExitCode == 0);
        Require(resume.StandardOutput.Contains(
            "MATRIX_RESUME_OK",
            StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(resume.StandardError));
        var resumedLedger = EvaluationJson.Deserialize<MatrixAttemptLedger>(
            await ReadBoundedResultAsync(ledgerPath));
        MatrixAttemptIntegrity.ValidateLedger(resumedLedger, plan, profile);
        Require(resumedLedger.Entries.Count == attempts.Count);
        Require(string.Equals(
            MatrixAttemptIntegrity.ComputeSetHash(attempts),
            summary.AttemptSetHash,
            StringComparison.Ordinal));
        await CheckMatrixOfflineBoundariesAsync(paths, temporaryRoot, plan, profile, ledger, summary,
            planPath, profilePath, ledgerPath, summaryPath, matrixRunId, environment);
        Console.WriteLine(
            $"MATRIX_SIZE attempts={ledgerBytes.Length} summary={summaryBytes.Length} markdown={markdownBytes.Length}");
    }

    private static async Task RunEvaluationJourneyAsync(
        AcceptancePaths paths,
        string temporaryRoot,
        string pipeName,
        AgentAccessIssuedCredential credential,
        string credentialTarget,
        string auditPath)
    {
        var sourceSha = await ReadSourceShaAsync(paths.Root);
        var dimensions = Enum.GetValues<AccessibilityDimension>();
        var aliases = new[]
        {
            "sample-target",
            "notepad",
            "file-explorer",
            "windows-settings",
            "edge",
            "vscode",
            "github-desktop",
            "calculator"
        };
        var plan = new EvaluationPlan(
            AgentAccessEvaluationVersion.Schema,
            "private-v0.8-runtime-acceptance",
            "agentaccess-semantic-score-1",
            sourceSha,
            SourcePackageId: null,
            DateTimeOffset.UtcNow,
            new EvaluationPrivacyPolicy(),
            aliases.Select(alias => new EvaluationScenarioPlan(
                    alias + "-runtime",
                    alias,
                    ApplicationFingerprint: null,
                    alias == "sample-target"
                        ? ScenarioMutationPolicy.SampleTargetOnly
                        : ScenarioMutationPolicy.ReadOnly,
                    dimensions,
                    MaximumElements: 1_200,
                    MaximumDurationMs: 60_000))
                .ToArray());
        EvaluationValidators.ValidatePlan(plan);

        var planPath = Path.Combine(temporaryRoot, "evaluation-plan.json");
        await File.WriteAllBytesAsync(
            planPath,
            EvaluationJson.Serialize(plan, writeIndented: true));
        var environment = new Dictionary<string, string>
        {
            ["AGENTACCESS_EVALUATION_SOURCE_SHA"] = sourceSha,
            ["AGENTACCESS_EVALUATION_PIPE_NAME"] = pipeName,
            ["AGENTACCESS_EVALUATION_CLIENT_ID"] = credential.ClientId,
            ["AGENTACCESS_EVALUATION_CREDENTIAL_TARGET"] = credentialTarget,
            ["AGENTACCESS_EVALUATION_SERVER_EXECUTABLE"] = paths.SecureApi,
            ["AGENTACCESS_EVALUATION_SERVER_SHA256"] = Sha256(paths.SecureApi),
            ["AGENTACCESS_EVALUATION_REQUEST_TIMEOUT_SECONDS"] = "30"
        };
        var profile = EvaluationJson.Deserialize<EvaluationWeightProfile>(
            await ReadBoundedResultAsync(paths.WeightProfile));
        var beforeFirst = ReadEvaluationActionAudits(
            auditPath,
            credential.ClientId);
        var first = await RunEvaluationPassAsync(
            paths,
            temporaryRoot,
            planPath,
            "private-v0.8-runtime-first",
            "first",
            environment,
            profile);
        ValidateLiveEvidence(first.Evidence, aliases, sourceSha);
        var firstAudits = NewAudits(
            beforeFirst,
            ReadEvaluationActionAudits(auditPath, credential.ClientId));
        var firstKeyHash = ValidateIdempotencyAudit(firstAudits);

        var beforeSecond = ReadEvaluationActionAudits(
            auditPath,
            credential.ClientId);
        var second = await RunEvaluationPassAsync(
            paths,
            temporaryRoot,
            planPath,
            "private-v0.8-runtime-second",
            "second",
            environment,
            profile);
        ValidateLiveEvidence(second.Evidence, aliases, sourceSha);
        var secondAudits = NewAudits(
            beforeSecond,
            ReadEvaluationActionAudits(auditPath, credential.ClientId));
        var secondKeyHash = ValidateIdempotencyAudit(secondAudits);
        Require(!string.Equals(
            firstKeyHash,
            secondKeyHash,
            StringComparison.Ordinal));

        var firstSample = first.Evidence.Scenarios.Single(value =>
            value.ApplicationAlias == "sample-target");
        var secondSample = second.Evidence.Scenarios.Single(value =>
            value.ApplicationAlias == "sample-target");
        ValidateObservedSampleAction(firstSample);
        ValidateObservedSampleAction(secondSample);
        Require(first.Evidence.RunId != second.Evidence.RunId);
        Require(firstSample.ApplicationFingerprint is null
            || string.Equals(
                firstSample.ApplicationFingerprint,
                secondSample.ApplicationFingerprint,
                StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(
            "PASS live observation begins before SampleTarget mutation");
        Console.WriteLine(
            "PASS live action idempotency is run and snapshot bound");
        Console.WriteLine(
            "PASS live fingerprints are version bound or absent");

        Process? duplicateSample = null;
        try
        {
            duplicateSample = StartProcess(paths.SampleTarget, temporaryRoot);
            _ = await WaitForWindowAsync(duplicateSample);
            var ambiguousPlan = plan with
            {
                PlanId = "private-v0.8-ambiguous-window",
                Scenarios = [plan.Scenarios.Single(value =>
                    value.ApplicationAlias == "sample-target")]
            };
            var ambiguousPlanPath = Path.Combine(
                temporaryRoot,
                "evaluation-ambiguous-plan.json");
            var ambiguousEvidencePath = Path.Combine(
                temporaryRoot,
                "evaluation-ambiguous-evidence.json");
            await File.WriteAllBytesAsync(
                ambiguousPlanPath,
                EvaluationJson.Serialize(ambiguousPlan, writeIndented: true));
            var ambiguousRun = await RunToolAsync(
                paths.EvaluationCli,
                temporaryRoot,
                [
                    "live",
                    ambiguousPlanPath,
                    "private-v0.8-runtime-ambiguous",
                    ambiguousEvidencePath
                ],
                environment,
                TimeSpan.FromMinutes(1));
            Require(ambiguousRun.ExitCode == 0);
            Require(string.IsNullOrWhiteSpace(ambiguousRun.StandardError));
            var ambiguousEvidence = EvaluationJson.Deserialize<EvaluationRunEvidence>(
                await ReadBoundedResultAsync(ambiguousEvidencePath));
            var ambiguousScenario = ambiguousEvidence.Scenarios.Single();
            Require(ambiguousScenario.CollectionStatus
                == EvaluationCollectionStatus.Blocked);
            Require(ambiguousScenario.ApplicationFingerprint is null);
            Require(ambiguousScenario.Limitations.Contains(
                EvaluationLimitationCode.WindowAmbiguous));
            Require(ambiguousScenario.Action is null);
            Console.WriteLine("PASS live runner rejects ambiguous windows");
        }
        finally
        {
            await StopProcessAsync(duplicateSample);
        }

        var comparisonPath = Path.Combine(
            temporaryRoot,
            "evaluation-comparison.json");
        var compare = await RunToolAsync(
            paths.EvaluationCli,
            temporaryRoot,
            [
                "compare",
                first.ReportPath,
                second.ReportPath,
                paths.WeightProfile,
                comparisonPath
            ],
            environment: null,
            TimeSpan.FromMinutes(1));
        Require(compare.ExitCode == 1);
        Require(compare.StandardOutput.Contains(
            "EVALUATION_COMPARE_OK",
            StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(compare.StandardError));
        var comparison = EvaluationJson.Deserialize<EvaluationComparison>(
            await ReadBoundedResultAsync(comparisonPath));
        Require(comparison.Classification == ScoreComparisonKind.NotComparable);
        Console.WriteLine(
            "EVALUATION_COMPARISON classification=NotComparable identity=unproven");

        var report = second.Report;
        foreach (var application in report.Applications)
        {
            Console.WriteLine(
                $"EVALUATION_MATRIX alias={application.ApplicationAlias} "
                + $"status={application.Status} score={application.Score?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not-evaluated"} "
                + $"coverage={application.Coverage} confidence={application.Confidence} "
                + $"findings={application.Findings.Count} "
                + $"limitations={string.Join(',', application.Limitations)}");
        }
        foreach (var finding in report.Applications.Single(value =>
                     value.ApplicationAlias == "sample-target").Findings)
        {
            Console.WriteLine(
                $"EVALUATION_FINDING alias=sample-target code={finding.Code} "
                + $"severity={finding.Severity} origin={finding.Origin}");
        }
        var rank = 0;
        foreach (var recommendation in report.Recommendations)
        {
            rank++;
            Console.WriteLine(
                $"EVALUATION_RECOMMENDATION rank={rank} "
                + $"alias={recommendation.ApplicationAlias} kind={recommendation.Kind} "
                + $"priority={recommendation.Priority} owner={recommendation.RequiresOwnerDecision} "
                + $"findings={string.Join(',', recommendation.FindingCodes)}");
        }
        Console.WriteLine(
            $"EVALUATION_SIZE firstEvidence={first.EvidenceBytes.Length} "
            + $"firstReport={first.ReportBytes.Length} "
            + $"secondEvidence={second.EvidenceBytes.Length} "
            + $"secondReport={second.ReportBytes.Length}");
    }

    private static async Task<EvaluationPass> RunEvaluationPassAsync(
        AcceptancePaths paths,
        string temporaryRoot,
        string planPath,
        string runId,
        string suffix,
        IReadOnlyDictionary<string, string> environment,
        EvaluationWeightProfile profile)
    {
        var evidencePath = Path.Combine(
            temporaryRoot,
            $"evaluation-evidence-{suffix}.json");
        var reportPath = Path.Combine(
            temporaryRoot,
            $"evaluation-report-{suffix}.json");
        var live = await RunToolAsync(
            paths.EvaluationCli,
            temporaryRoot,
            ["live", planPath, runId, evidencePath],
            environment,
            TimeSpan.FromMinutes(3));
        Require(live.ExitCode == 0);
        Require(live.StandardOutput.Contains(
            "EVALUATION_LIVE_OK",
            StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(live.StandardError));
        var evidenceBytes = await ReadBoundedResultAsync(evidencePath);
        RequirePrivacySafeDefaultOutput(evidenceBytes, temporaryRoot);
        var evidence = EvaluationJson.Deserialize<EvaluationRunEvidence>(
            evidenceBytes);

        var score = await RunToolAsync(
            paths.EvaluationCli,
            temporaryRoot,
            ["score", evidencePath, paths.WeightProfile, reportPath],
            environment: null,
            TimeSpan.FromMinutes(1));
        Require(score.ExitCode == 0);
        Require(score.StandardOutput.Contains(
            "EVALUATION_SCORE_OK",
            StringComparison.Ordinal));
        Require(string.IsNullOrWhiteSpace(score.StandardError));
        var reportBytes = await ReadBoundedResultAsync(reportPath);
        RequirePrivacySafeDefaultOutput(reportBytes, temporaryRoot);
        var report = EvaluationJson.Deserialize<EvaluationRunReport>(reportBytes);
        EvaluationReportValidator.Validate(report, profile);
        return new EvaluationPass(
            evidence,
            report,
            evidencePath,
            reportPath,
            evidenceBytes,
            reportBytes);
    }

    private static void ValidateLiveEvidence(
        EvaluationRunEvidence evidence,
        IReadOnlyList<string> aliases,
        string sourceSha)
    {
        EvaluationValidators.ValidateRunEvidence(evidence);
        Require(evidence.SourceCommitSha == sourceSha);
        Require(evidence.Scenarios.Count == aliases.Count);
        Require(evidence.Scenarios.Select(value => value.ApplicationAlias)
            .SequenceEqual(aliases));
        Require(evidence.Scenarios.Single(value =>
                value.ApplicationAlias == "sample-target")
            .MutationPolicy == ScenarioMutationPolicy.SampleTargetOnly);
        Require(evidence.Scenarios.Where(value =>
                value.ApplicationAlias != "sample-target")
            .All(value => value.MutationPolicy == ScenarioMutationPolicy.ReadOnly));
        Require(evidence.Scenarios.All(value =>
            value.ApplicationFingerprint is not null
            || value.Limitations.Contains(
                EvaluationLimitationCode.ApplicationIdentityUnavailable)));
    }

    private static void ValidateObservedSampleAction(
        ScenarioEvaluationEvidence sample)
    {
        Require(sample.CollectionStatus == EvaluationCollectionStatus.Evaluated);
        Require(sample.Action is
        { ActionsAttempted: 1, ActionsSucceeded: 1, ActionsVerified: 1 });
        Require(sample.Observation is
        {
            ExpectedSemanticChanges: 1,
            ObservedSemanticChanges: 1,
            CapturesSucceeded: >= 2
        });
    }

    private static IReadOnlyList<AgentAccessAuditEvent> ReadEvaluationActionAudits(
        string path,
        string clientId)
    {
        if (!File.Exists(path))
        {
            return [];
        }
        return File.ReadLines(path)
            .Select(line => JsonSerializer.Deserialize<AgentAccessAuditEvent>(
                line,
                AuthorizationJson.CreateOptions()))
            .Where(value => value is not null
                && value.ClientId == clientId
                && value.Operation == "actions.execute")
            .Cast<AgentAccessAuditEvent>()
            .OrderBy(value => value.Sequence)
            .ToArray();
    }

    private static AgentAccessAuditEvent[] NewAudits(
        IReadOnlyList<AgentAccessAuditEvent> before,
        IReadOnlyList<AgentAccessAuditEvent> after)
    {
        var sequence = before.Count == 0 ? 0 : before[^1].Sequence;
        return after.Where(value => value.Sequence > sequence).ToArray();
    }

    private static string ValidateIdempotencyAudit(
        IReadOnlyList<AgentAccessAuditEvent> audits)
    {
        Require(audits.Any(value =>
            value.Outcome == AuthorizationAuditOutcome.Succeeded));
        Require(audits.Any(value =>
            value.Outcome == AuthorizationAuditOutcome.Replayed
            && value.ReasonCode == "IDEMPOTENT_REPLAY"));
        var hashes = audits
            .Select(value => value.IdempotencyKeyHash)
            .Where(value => value is not null)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Require(hashes.Length == 1);
        return hashes[0]!;
    }

    private static void RequirePrivacySafeDefaultOutput(
        ReadOnlySpan<byte> content,
        string temporaryRoot)
    {
        var text = Encoding.UTF8.GetString(content);
        foreach (var forbidden in new[]
        {
            temporaryRoot,
            Environment.UserName,
            Environment.MachineName,
            "nativeWindowHandle",
            "processId",
            "commandLine",
            "windowTitle",
            "elementName",
            "elementValue"
        }.Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            Require(!text.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static async Task<byte[]> ReadBoundedResultAsync(string path)
    {
        var info = new FileInfo(path);
        Require(info.Exists);
        Require(!info.Attributes.HasFlag(FileAttributes.ReparsePoint));
        Require(info.Length is > 0 and <= 16 * 1024 * 1024);
        return await File.ReadAllBytesAsync(path);
    }

    private static IReadOnlyList<string> ReadAuditCodes(string path)
    {
        if (!File.Exists(path)) return [];
        var result = new List<string>();
        foreach (var line in File.ReadLines(path).TakeLast(64))
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var operation = root.GetProperty("operation").GetString();
            if (operation is not ("actions.preview" or "actions.execute"
                or "observations.start"))
            {
                continue;
            }
            result.Add(
                $"EVALUATION_AUDIT operation={operation} "
                + $"outcome={root.GetProperty("outcome").GetString()} "
                + $"reason={root.GetProperty("reasonCode").GetString()} "
                + $"error={(root.GetProperty("errorCode").ValueKind == JsonValueKind.Null ? "none" : root.GetProperty("errorCode").GetString())}");
        }
        return result;
    }

    private static async Task<string> ReadSourceShaAsync(string root)
    {
        var result = await RunToolAsync(
            "git",
            root,
            ["rev-parse", "HEAD"],
            environment: null,
            ProcessTimeout);
        var value = result.StandardOutput.Trim();
        Require(result.ExitCode == 0);
        Require(string.IsNullOrWhiteSpace(result.StandardError));
        Require(value.Length == 40 && value.All(Uri.IsHexDigit));
        return value.ToLowerInvariant();
    }

    private static async Task<ToolResult> RunToolAsync(
        string path,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        TimeSpan timeout)
    {
        using var process = StartProcess(
            path,
            workingDirectory,
            environment,
            arguments: arguments);
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(timeout);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(ProcessTimeout);
            }
            throw;
        }
        var output = await standardOutput;
        var error = await standardError;
        Require(output.Length <= 128_000);
        Require(error.Length <= 128_000);
        return new ToolResult(process.ExitCode, output, error);
    }

    private static async Task RunConnectionPressureAsync(
        string pipeName,
        string secureApiPath,
        AgentAccessIssuedCredential credential)
    {
        await using var first = NewClient(
            pipeName,
            secureApiPath,
            credential);
        await using var second = NewClient(
            pipeName,
            secureApiPath,
            credential);
        await first.ConnectAsync();
        using (var keepAlive = new CancellationTokenSource())
        {
            var firstKeepAlive = KeepAliveAsync(
                first,
                keepAlive.Token);
            await second.ConnectAsync();
            Console.WriteLine("PASS live external two-instance admission");
            var secondKeepAlive = KeepAliveAsync(
                second,
                keepAlive.Token);
            await using (var rejected = NewClient(
                pipeName,
                secureApiPath,
                credential))
            {
                await ExpectConnectRejectedAsync(
                    rejected,
                    "EXTERNAL_CONNECTION_LIMIT");
            }
            Console.WriteLine("PASS live external per-client pressure rejection");

            keepAlive.Cancel();
            await Task.WhenAll(firstKeepAlive, secondKeepAlive);
        }

        await ExpectStatusAsync(
            second,
            ExternalOperation.ServiceInfo,
            new { },
            200);
        await first.DisposeAsync();
        await using (var replacement = NewClient(
            pipeName,
            secureApiPath,
            credential))
        {
            await replacement.ConnectAsync();
        }
        Console.WriteLine("PASS live external rejected slot accounting");

        await second.DisposeAsync();
        await using (var countBound = NewClient(
            pipeName,
            secureApiPath,
            credential))
        {
            await countBound.ConnectAsync();
            for (var request = 0; request < 32; request++)
            {
                await ExpectStatusAsync(
                    countBound,
                    ExternalOperation.ServiceInfo,
                    new { },
                    200);
            }

            await ExpectRequestRejectedAsync(
                countBound,
                "EXTERNAL_REQUEST_LIMIT");
        }
        Console.WriteLine("PASS live external request-count exhaustion");

        await using var idle = NewClient(
            pipeName,
            secureApiPath,
            credential);
        await idle.ConnectAsync();
        await Task.Delay(TimeSpan.FromSeconds(11));
        await ExpectRequestRejectedAsync(idle, expectedCode: null);
        Console.WriteLine("PASS live external idle cleanup");
    }

    private static async Task KeepAliveAsync(
        ExternalGatewayClient client,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(5),
                    cancellationToken);
                await client.SendAsync(
                    ExternalOperation.ServiceInfo,
                    new { });
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static async Task ExpectConnectRejectedAsync(
        ExternalGatewayClient client,
        string expectedCode)
    {
        try
        {
            await client.ConnectAsync();
            throw new InvalidOperationException(
                "An over-capacity connection was admitted.");
        }
        catch (ExternalProtocolException ex)
        {
            if (ex.ErrorCode != expectedCode)
            {
                throw new InvalidOperationException(
                    $"ConnectionPressure:{ex.ErrorCode}");
            }
            Require(!client.IsConnected);
        }
        catch (TimeoutException)
        {
            Require(!client.IsConnected);
        }
    }

    private static async Task ExpectRequestRejectedAsync(
        ExternalGatewayClient client,
        string? expectedCode)
    {
        try
        {
            await client.SendAsync(
                ExternalOperation.ServiceInfo,
                new { });
            throw new InvalidOperationException(
                "A bounded connection accepted work after its limit.");
        }
        catch (ExternalProtocolException ex)
        {
            if (expectedCode is not null
                && ex.ErrorCode != expectedCode)
            {
                throw new InvalidOperationException(
                    $"RequestPressure:{ex.ErrorCode}");
            }
            Require(!client.IsConnected);
        }
        catch (IOException) when (expectedCode is null)
        {
            Require(!client.IsConnected);
        }
    }

    private static async Task RunExternalJourneyAsync(
        string pipeName,
        string secureApiPath,
        AgentAccessIssuedCredential credential,
        AgentAccessAuthorizationService authorization,
        AgentAccessWindowsIdentityBindingRecord binding,
        string sid,
        long targetHandle,
        int port)
    {
        await using var client = NewClient(
            pipeName,
            secureApiPath,
            credential);
        var ready = await client.ConnectAsync();
        Require(ready.AuthorizationRevision == authorization.Snapshot().Revision);
        Require(ready.ActionsAvailable);
        Console.WriteLine("PASS live external handshake and revision-bound ready");
        await ExpectStatusAsync(client, ExternalOperation.ServiceInfo, new { }, 200);
        await ExpectStatusAsync(client, ExternalOperation.GatewayHealth, new { }, 200);
        await ExpectStatusAsync(client, ExternalOperation.ProviderHealth, new { }, 200);
        await ExpectStatusAsync(client, ExternalOperation.WindowsList, new { }, 200);

        var capture = await ExpectStatusAsync(
            client,
            ExternalOperation.SnapshotCaptureHandle,
            new { nativeWindowHandle = targetHandle },
            200);
        var snapshot = capture.Body.GetProperty("snapshot");
        var snapshotId = snapshot.GetProperty("id").GetString()!;
        var toggle = FindToggleElement(snapshot);
        var elementId = toggle.ElementId;
        Console.WriteLine("PASS live external fixed read and capture routes");
        await ExpectStatusAsync(
            client,
            ExternalOperation.SnapshotsList,
            new { limit = 20 },
            200);
        await ExpectStatusAsync(client, ExternalOperation.SnapshotLatest, new { }, 200);
        await ExpectStatusAsync(
            client,
            ExternalOperation.SnapshotGet,
            new { snapshotId },
            200);
        await ExpectStatusAsync(
            client,
            ExternalOperation.SnapshotTree,
            new { snapshotId },
            200);
        await ExpectStatusAsync(
            client,
            ExternalOperation.SnapshotElement,
            new { snapshotId, elementId },
            200);
        await ExpectStatusAsync(
            client,
            ExternalOperation.ElementSearch,
            new { snapshotId, q = (string?)null, role = (string?)null, limit = 50 },
            200);

        await ProbeObservationStartAsync(
            port,
            credential,
            targetHandle);
        var observation = await ExpectStatusAsync(
            client,
            ExternalOperation.ObservationStart,
            ObservationStart(targetHandle),
            201);
        var observationId = observation.Body.GetProperty("sessionId").GetString()!;
        await ExpectStatusAsync(
            client,
            ExternalOperation.ObservationStatus,
            new { sessionId = observationId },
            200);
        await ExpectStatusAsync(
            client,
            ExternalOperation.ObservationEvents,
            new { sessionId = observationId, after = 0L, limit = 50 },
            200);
        await ExpectStatusAsync(
            client,
            ExternalOperation.ObservationRefresh,
            new { sessionId = observationId },
            202);
        await ExpectStatusAsync(
            client,
            ExternalOperation.ObservationStop,
            new { sessionId = observationId },
            200,
            204);
        Console.WriteLine("PASS live external observation lifecycle");

        var action = new SecureUiActionRequest(
            new UiActionRequest(
                snapshotId,
                elementId,
                UiActionKind.Toggle,
                toggle.Value,
                Confirmed: true),
            new UiActionPostcondition(
                ExpectedToggleState: toggle.State));
        await ExpectStatusAsync(
            client,
            ExternalOperation.ActionPreview,
            action,
            200);
        const string idempotencyKey = "runtime-focus-replay-0001";
        // Observe this first action only; fixture setup and explicit focus are
        // intentionally excluded from the desktop-safety diagnostic interval.
        // This independent test witness never changes the action outcome.
        using (var desktop = new ActionWorkerSafetyMonitor())
        {
            try
            {
                await ExpectStatusAsync(
                    client,
                    ExternalOperation.ActionExecute,
                    action,
                    idempotencyKey,
                    200);
            }
            catch (InvalidOperationException)
            {
                var desktopStatus = "stable";
                try { desktop.EnsureUnchanged(); }
                catch (ForegroundSafetyException) { desktopStatus = "foreground-changed"; }
                catch (ActionWorkerPointerException) { desktopStatus = "pointer-changed"; }
                Console.Error.WriteLine(
                    $"DIAG external first action: desktop={desktopStatus}");
                throw;
            }
        }
        Console.WriteLine("PASS live external guarded action and replay");
        await ExpectStatusAsync(
            client,
            ExternalOperation.ActionExecute,
            action,
            idempotencyKey,
            200);

        _ = RetryMutation(() => authorization.CreateGrant(
            new CreateAgentAccessGrantRequest(
                credential.ClientId,
                AuthorizationEffect.Allow,
                AgentAccessCapability.WindowsRead,
                new AgentAccessScope(),
                Description: "Runtime revision invalidation")));
        await ExpectDisconnectedAsync(client);
        await client.ConnectAsync();
        await ExpectStatusAsync(client, ExternalOperation.ServiceInfo, new { }, 200);
        Console.WriteLine("PASS live external revision and identity invalidation");

        _ = RetryMutation(() => authorization.DisableWindowsIdentityBinding(
            binding.BindingId,
            DateTimeOffset.UtcNow));
        await ExpectDisconnectedAsync(client);
        _ = RetryMutation(() => authorization.CreateWindowsIdentityBinding(
            new CreateAgentAccessWindowsIdentityBindingRequest(
                credential.ClientId,
                sid,
                Environment.ProcessPath!,
                Sha256(Environment.ProcessPath!))));
        await client.ConnectAsync();
        await ExpectStatusAsync(client, ExternalOperation.ServiceInfo, new { }, 200);
    }

    private static async Task ProbeObservationStartAsync(
        int port,
        AgentAccessIssuedCredential credential,
        long targetHandle)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"http://127.0.0.1:{port}/v1/observations/");
        request.Headers.TryAddWithoutValidation(
            "X-AgentAccess-Client-Id",
            credential.ClientId);
        request.Headers.TryAddWithoutValidation(
            "X-AgentAccess-Client-Secret",
            credential.Secret);
        request.Content = new StringContent(
            JsonSerializer.Serialize(
                ObservationStart(targetHandle),
                ExternalJson.Options),
            System.Text.Encoding.UTF8,
            "application/json");
        using var response = await client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        string sessionId;
        try
        {
            using var document = JsonDocument.Parse(bytes);
            Require(document.RootElement.ValueKind == JsonValueKind.Object);
            sessionId = document.RootElement.GetProperty("sessionId")
                .GetString()!;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(
                $"DirectObservationStart:{(int)response.StatusCode}:bytes={bytes.Length}");
        }

        using var stop = new HttpRequestMessage(
            HttpMethod.Delete,
            $"http://127.0.0.1:{port}/v1/observations/{sessionId}");
        stop.Headers.TryAddWithoutValidation(
            "X-AgentAccess-Client-Id",
            credential.ClientId);
        stop.Headers.TryAddWithoutValidation(
            "X-AgentAccess-Client-Secret",
            credential.Secret);
        using var stopped = await client.SendAsync(stop);
        Require((int)stopped.StatusCode is 200 or 204);
    }

    private static async Task<Process> RunMcpJourneyAsync(
        AcceptancePaths paths,
        string workingDirectory,
        string pipeName,
        AgentAccessIssuedCredential credential,
        AgentAccessAuthorizationService authorization,
        AgentAccessGrantRecord grant,
        AgentAccessWindowsIdentityBindingRecord binding,
        string sid,
        long targetHandle,
        Process secureApi,
        int port,
        IReadOnlyDictionary<string, string> secureEnvironment)
    {
        using var mcp = StartProcess(
            paths.Mcp,
            workingDirectory,
            McpEnvironment(
                pipeName,
                credential,
                paths.SecureApi,
                enableActions: true),
            redirectInput: true);
        var rpc = new JsonRpcProcess(mcp);
        var initialize = await rpc.RequestAsync(
            1,
            "initialize",
            new
            {
                protocolVersion = "2025-11-25",
                capabilities = new { },
                clientInfo = new
                {
                    name = "agentaccess-runtime-acceptance",
                    version = "0.5"
                }
            });
        Require(initialize.GetProperty("result")
            .GetProperty("protocolVersion").GetString() == "2025-11-25");
        await rpc.NotifyAsync("notifications/initialized", new { });

        var tools = await rpc.RequestAsync(2, "tools/list", new { });
        Require(tools.GetProperty("result").GetProperty("tools")
            .GetArrayLength() == 18);
        var resources = await rpc.RequestAsync(3, "resources/list", new { });
        var templates = await rpc.RequestAsync(
            4,
            "resources/templates/list",
            new { });
        var resourceCount = resources.GetProperty("result")
            .GetProperty("resources").GetArrayLength();
        var templateCount = templates.GetProperty("result")
            .GetProperty("resourceTemplates").GetArrayLength();
        Require(resourceCount + templateCount == 12);
        Console.WriteLine("PASS live MCP initialize and exact inventory");

        await rpc.ToolAsync(10, "agent_gateway_health", new { });
        await rpc.ToolAsync(11, "agent_provider_health", new { });
        await rpc.ToolAsync(12, "agent_windows_list", new { });
        var capture = await rpc.ToolAsync(
            13,
            "agent_snapshot_capture",
            new { nativeWindowHandle = targetHandle });
        var capturedBody = GatewayBody(capture);
        var snapshot = capturedBody.GetProperty("snapshot");
        var snapshotId = snapshot.GetProperty("id").GetString()!;
        var toggle = FindToggleElement(snapshot);
        var elementId = toggle.ElementId;
        await rpc.ToolAsync(14, "agent_snapshots_list", new { limit = 20 });
        await rpc.ToolAsync(15, "agent_snapshot_latest", new { });
        await rpc.ToolAsync(16, "agent_snapshot_get", new { snapshotId });
        await rpc.ToolAsync(
            17,
            "agent_snapshot_element",
            new { snapshotId, elementId });
        await rpc.ToolAsync(
            18,
            "agent_elements_search",
            new { snapshotId, query = (string?)null, role = (string?)null, limit = 50 });

        var observation = await rpc.ToolAsync(
            19,
            "agent_observation_start",
            ObservationStartArguments(targetHandle));
        var observationId = GatewayBody(observation)
            .GetProperty("sessionId").GetString()!;
        await rpc.ToolAsync(
            20,
            "agent_observation_status",
            new { sessionId = observationId });
        await rpc.ToolAsync(
            21,
            "agent_observation_events",
            new { sessionId = observationId, after = 0L, limit = 50 });
        await rpc.ToolAsync(
            22,
            "agent_observation_refresh",
            new { sessionId = observationId });
        await rpc.ToolAsync(
            23,
            "agent_observation_stop",
            new { sessionId = observationId });
        await rpc.ToolAsync(
            24,
            "agent_action_preview",
            new
            {
                snapshotId,
                elementId,
                action = "toggle",
                value = toggle.Value,
                confirmed = true
            });
        const string mcpIdempotencyKey = "mcp-focus-replay-0001";
        var actionArguments = new
        {
            snapshotId,
            elementId,
            action = "toggle",
            value = toggle.Value,
            confirmed = true,
            idempotencyKey = mcpIdempotencyKey,
            expectedToggleState = toggle.State.ToString().ToLowerInvariant()
        };
        await rpc.ToolAsync(25, "agent_action_execute", actionArguments);
        await rpc.ToolAsync(26, "agent_action_execute", actionArguments);
        Console.WriteLine("PASS live MCP semantic routes and guarded replay");

        _ = RetryMutation(() => authorization.DeleteGrant(grant.GrantId));
        var revisionLoss = await rpc.RequestAsync(
            27,
            "tools/call",
            new { name = "agent_gateway_health", arguments = new { } });
        Require(IsToolError(revisionLoss));
        var replacementGrant = RetryMutation(() => authorization.CreateGrant(
            new CreateAgentAccessGrantRequest(
                credential.ClientId,
                AuthorizationEffect.Allow,
                AgentAccessCapability.All,
                new AgentAccessScope(),
                ApprovalRequirement.None)));
        _ = replacementGrant;
        await rpc.ToolAsync(28, "agent_gateway_health", new { });

        _ = RetryMutation(() => authorization.DisableWindowsIdentityBinding(
            binding.BindingId,
            DateTimeOffset.UtcNow));
        var identityLoss = await rpc.RequestAsync(
            29,
            "tools/call",
            new { name = "agent_gateway_health", arguments = new { } });
        Require(IsToolError(identityLoss));
        _ = RetryMutation(() => authorization.CreateWindowsIdentityBinding(
            new CreateAgentAccessWindowsIdentityBindingRequest(
                credential.ClientId,
                sid,
                paths.Mcp,
                Sha256(paths.Mcp))));
        await rpc.ToolAsync(30, "agent_gateway_health", new { });
        Console.WriteLine("PASS live MCP revision and identity loss recovery");

        var afterCancellation = await rpc.CancelThenRequestAsync(
            31,
            "tools/call",
            new
            {
                name = "agent_snapshot_capture",
                arguments = new { nativeWindowHandle = targetHandle }
            },
            32,
            "tools/call",
            new { name = "agent_gateway_health", arguments = new { } });
        Require(IsToolError(afterCancellation)
            || afterCancellation.TryGetProperty("result", out _));
        await rpc.ToolAsync(33, "agent_gateway_health", new { });
        Console.WriteLine(
            "PASS live MCP cancellation settlement and later session health");

        await StopProcessAsync(secureApi);
        var gatewayLoss = await rpc.RequestAsync(
            34,
            "tools/call",
            new { name = "agent_gateway_health", arguments = new { } });
        Require(IsToolError(gatewayLoss));
        Console.WriteLine("PASS live MCP forced gateway loss");

        Process? replacement = null;
        try
        {
            replacement = StartProcess(
                paths.SecureApi,
                workingDirectory,
                secureEnvironment);
            await WaitForHealthAsync(port, replacement);
            await rpc.ToolAsync(35, "agent_gateway_health", new { });
            Console.WriteLine("PASS live MCP gateway restart and later reconnect");

            mcp.StandardInput.Close();
            await mcp.WaitForExitAsync().WaitAsync(ProcessTimeout);
            Require(mcp.ExitCode == 0);
            return replacement;
        }
        catch
        {
            await StopProcessAsync(replacement);
            throw;
        }
    }

    private static ExternalGatewayClient NewClient(
        string pipeName,
        string serverPath,
        AgentAccessIssuedCredential credential) =>
        new(new ExternalClientOptions(
            pipeName,
            credential.ClientId,
            credential.Secret,
            serverPath,
            Sha256(serverPath),
            "AgentAccess runtime acceptance",
            AgentAccessVersion.Product,
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(20)));

    private static async Task<ExternalGatewayResponse> ExpectStatusAsync<T>(
        ExternalGatewayClient client,
        ExternalOperation operation,
        T payload,
        params int[] statuses) =>
        await ExpectStatusAsync(client, operation, payload, null, statuses);

    private static async Task<ExternalGatewayResponse> ExpectStatusAsync<T>(
        ExternalGatewayClient client,
        ExternalOperation operation,
        T payload,
        string? idempotencyKey,
        params int[] statuses)
    {
        try
        {
            var response = await client.SendAsync(
                operation,
                payload,
                idempotencyKey);
            if (!statuses.Contains(response.StatusCode))
            {
                var errorCode = response.Body.ValueKind == JsonValueKind.Object
                    && response.Body.TryGetProperty(
                        "errorCode",
                        out var errorCodeElement)
                        ? errorCodeElement.GetString()
                        : null;
                var diagnostic = operation == ExternalOperation.ActionExecute
                    && response.StatusCode == 422
                        ? BoundedActionStatus(response.Body)
                        : string.Empty;
                throw new InvalidOperationException(
                    $"{operation}:status={response.StatusCode}:"
                    + (errorCode ?? "no-error-code")
                    + diagnostic);
            }
            return response;
        }
        catch (ExternalProtocolException ex)
        {
            throw new InvalidOperationException(
                $"{operation}:{ex.ErrorCode}:"
                + (ex.InnerException is JsonException json
                    ? json.Message
                    : "no-inner-json"));
        }
    }

    // The Secure API intentionally returns structured action failures at HTTP 422.
    // These fixed-shape, code-only diagnostics cannot expose UI text, paths, or secrets.
    private static string BoundedActionStatus(JsonElement body)
    {
        var result = ObjectMember(body, "result");
        var postcondition = ObjectMember(body, "postcondition");
        return ";resultSucceeded=" + SafeBoolean(result, "succeeded")
            + ";resultCode=" + SafeCode(result, "errorCode")
            + ";verificationCode=" + SafeCode(body, "verificationErrorCode")
            + ";postconditionSatisfied=" + SafeBoolean(postcondition, "satisfied")
            + ";postconditionCode=" + SafeCode(postcondition, "errorCode");
    }

    private static JsonElement ObjectMember(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var member)
            && member.ValueKind == JsonValueKind.Object
                ? member : default;
    }

    private static string SafeBoolean(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var member))
        {
            return "unknown";
        }

        return member.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "unknown"
        };
    }

    private static string SafeCode(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var member)
            || member.ValueKind != JsonValueKind.String)
        {
            return "none";
        }

        var code = member.GetString();
        return code is { Length: >= 1 and <= 64 }
            && code.All(character => character is >= 'A' and <= 'Z'
                or >= '0' and <= '9' or '_')
                ? code : "unrecognized";
    }

    private static async Task ExpectDisconnectedAsync(
        ExternalGatewayClient client)
    {
        try
        {
            _ = await client.SendAsync(
                ExternalOperation.ServiceInfo,
                new { });
            throw new InvalidOperationException(
                "A changed authorization revision or identity remained usable.");
        }
        catch (ExternalProtocolException)
        {
            Require(!client.IsConnected);
        }
    }

    private static object ObservationStart(long handle) => new
    {
        schemaVersion = AgentAccessObservationVersion.Schema,
        nativeWindowHandle = handle,
        debounceMs = 50,
        captureTimeoutMs = 5000,
        journalCapacity = 50,
        snapshotCapacity = 5,
        signalCapacity = 32,
        maxConsecutiveFailures = 3,
        maxDepth = 12,
        maxElements = 1200,
        maxValueLength = 4000
    };

    private static object ObservationStartArguments(long handle) => new
    {
        nativeWindowHandle = handle,
        debounceMs = 50,
        captureTimeoutMs = 5000,
        journalCapacity = 50,
        snapshotCapacity = 5,
        signalCapacity = 32,
        maxConsecutiveFailures = 3,
        maxDepth = 12,
        maxElements = 1200,
        maxValueLength = 4000
    };

    private static ToggleTarget FindToggleElement(JsonElement snapshot)
    {
        foreach (var element in snapshot.GetProperty("elements")
            .EnumerateArray())
        {
            if (element.GetProperty("supportedActions")
                .EnumerateArray()
                .Any(action => action.GetString() == "toggle"))
            {
                var current = element.GetProperty("state")
                    .GetProperty("toggleState").GetString();
                var state = string.Equals(
                    current,
                    "on",
                    StringComparison.Ordinal)
                        ? UiToggleState.Off
                        : UiToggleState.On;
                return new ToggleTarget(
                    element.GetProperty("id").GetString()!,
                    state,
                    state == UiToggleState.On ? "on" : "off");
            }
        }

        throw new InvalidOperationException(
            "The synthetic target exposed no toggle semantic element.");
    }

    private static JsonElement GatewayBody(JsonElement toolResponse)
    {
        var text = toolResponse.GetProperty("result")
            .GetProperty("content")[0]
            .GetProperty("text").GetString()!;
        using var outer = JsonDocument.Parse(text);
        Require(outer.RootElement.GetProperty("statusCode").GetInt32()
            is >= 200 and < 300);
        return outer.RootElement.GetProperty("body").Clone();
    }

    private static bool IsToolError(JsonElement response) =>
        response.TryGetProperty("error", out _)
        || response.TryGetProperty("result", out var result)
            && result.TryGetProperty("isError", out var isError)
            && isError.GetBoolean();

    private static Dictionary<string, string> McpEnvironment(
        string pipeName,
        AgentAccessIssuedCredential credential,
        string serverPath,
        bool enableActions) => new()
        {
            ["AGENTACCESS_MCP_PIPE_NAME"] = pipeName,
            ["AGENTACCESS_MCP_CLIENT_ID"] = credential.ClientId,
            ["AGENTACCESS_MCP_CLIENT_SECRET"] = credential.Secret,
            ["AGENTACCESS_MCP_SERVER_EXECUTABLE"] = serverPath,
            ["AGENTACCESS_MCP_SERVER_SHA256"] = Sha256(serverPath),
            ["AGENTACCESS_MCP_ENABLE_ACTIONS"] = enableActions ? "1" : "0",
            ["AGENTACCESS_MCP_REQUEST_TIMEOUT_SECONDS"] = "20"
        };

    private static Process StartProcess(
        string path,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null,
        bool redirectInput = false,
        IReadOnlyList<string>? arguments = null)
    {
        // Child processes must not hold their own disposable evidence tree as
        // a Windows current-working-directory handle after acceptance teardown.
        // All evidence/authorization/output paths are explicitly passed in
        // arguments or environment; repository-scoped git retains its CWD.
        var temporaryParent = Path.GetFullPath(Path.GetTempPath())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var requestedWorkingDirectory = Path.GetFullPath(workingDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var disposableWorkingDirectory = requestedWorkingDirectory.StartsWith(
            temporaryParent + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
        var launchWorkingDirectory = disposableWorkingDirectory
            ? temporaryParent
            : requestedWorkingDirectory;
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = launchWorkingDirectory,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (environment is not null)
        {
            foreach (var item in environment)
            {
                start.Environment[item.Key] = item.Value;
            }
        }
        if (arguments is not null)
        {
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }
        }

        return Process.Start(start)
            ?? throw new InvalidOperationException(
                "An acceptance process could not start.");
    }

    private static async Task<long> WaitForWindowAsync(Process process)
    {
        var deadline = DateTimeOffset.UtcNow + ProcessTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            process.Refresh();
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    "The synthetic target exited before acceptance.");
            }

            if (process.MainWindowHandle != IntPtr.Zero)
            {
                return process.MainWindowHandle.ToInt64();
            }

            await Task.Delay(100);
        }

        throw new TimeoutException(
            "The synthetic target did not become ready.");
    }

    private static async Task WaitForHealthAsync(int port, Process process)
    {
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(2)
        };
        var deadline = DateTimeOffset.UtcNow + ProcessTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    "The secure host exited before acceptance.");
            }

            try
            {
                using var response = await client.GetAsync(
                    $"http://127.0.0.1:{port}/v1/health");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // The bounded startup poll continues.
            }
            catch (TaskCanceledException)
            {
                // The bounded startup poll continues.
            }

            await Task.Delay(100);
        }

        throw new TimeoutException(
            "The secure host did not become ready.");
    }

    private static async Task WaitForExternalConnectionsToDrainAsync(
        int port,
        Process process)
    {
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(2)
        };
        var deadline = DateTimeOffset.UtcNow + ProcessTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    "The secure host exited before external connection cleanup.");
            }

            try
            {
                using var response = await client.GetAsync(
                    $"http://127.0.0.1:{port}/v1/health");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    using var document = JsonDocument.Parse(
                        await response.Content.ReadAsByteArrayAsync());
                    var activeConnections = document.RootElement
                        .GetProperty("externalGateway")
                        .GetProperty("activeConnections")
                        .GetInt32();
                    if (activeConnections == 0)
                    {
                        return;
                    }
                }
            }
            catch (HttpRequestException)
            {
                // The bounded cleanup poll continues.
            }
            catch (TaskCanceledException)
            {
                // The bounded cleanup poll continues.
            }

            await Task.Delay(100);
        }

        throw new TimeoutException(
            "The external gateway did not release prior connections in time.");
    }

    private static int FindLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task StopProcessAsync(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(ProcessTimeout);
            }
        }
        catch
        {
            // Cleanup is verified by the owning process census.
        }
        finally
        {
            process.Dispose();
        }
    }

    // Accept only verified cleanup of this RunAsync invocation's owned temporary root.
    // Windows can briefly retain file handles after owned children have exited;
    // repeated deletion is bounded and never a retry of a semantic action.
    private static async Task<int> DeleteTemporaryEvidenceAsync(string temporaryRoot)
    {
        const int maximumAttempts = 12;
        for (var attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            try
            {
                Directory.Delete(temporaryRoot, recursive: true);
                if (Directory.Exists(temporaryRoot))
                {
                    throw new IOException("Temporary acceptance evidence still exists.");
                }
                return attempt;
            }
            catch (DirectoryNotFoundException) when (!Directory.Exists(temporaryRoot))
            {
                // Treat a missing child as success only when the owned root is also gone.
                return attempt;
            }
            catch (IOException) when (attempt < maximumAttempts)
            {
                await Task.Delay(250);
            }
            catch (UnauthorizedAccessException) when (attempt < maximumAttempts)
            {
                await Task.Delay(250);
            }
        }

        throw new InvalidOperationException("Temporary evidence cleanup retry bound exhausted.");
    }

    private static HashSet<int> RelevantProcessIds(AcceptancePaths paths)
    {
        var names = new[]
        {
            Path.GetFileNameWithoutExtension(paths.SecureApi),
            Path.GetFileNameWithoutExtension(paths.SampleTarget),
            Path.GetFileNameWithoutExtension(paths.Mcp),
            Path.GetFileNameWithoutExtension(paths.ProviderWorker),
            Path.GetFileNameWithoutExtension(paths.EvaluationCli)
        };
        var result = new HashSet<int>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (names.Contains(
                    process.ProcessName,
                    StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(process.Id);
                }
            }
        }

        return result;
    }

    private static async Task AssertNoNewOwnedProcessAsync(
        AcceptancePaths paths,
        IReadOnlySet<int> baseline)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var remaining = RelevantProcessIds(paths);
            if (remaining.All(baseline.Contains))
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException(
            "A harness-created AgentAccess process remained after cleanup.");
    }

    private static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent(
            TokenAccessLevels.Query);
        return identity.User?.Value
            ?? throw new InvalidOperationException(
                "The current Windows identity is unavailable.");
    }

    private static string Sha256(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream))
            .ToLowerInvariant();
    }

    private static T RetryMutation<T>(Func<T> mutation)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return mutation();
            }
            catch (AuthorizationStoreException) when (attempt < 19)
            {
                Thread.Sleep(100);
            }
            catch (IOException) when (attempt < 19)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static string BoundedMessage(Exception exception)
    {
        if (exception is ExternalProtocolException protocol)
        {
            return protocol.ErrorCode;
        }

        var message = exception.Message.ReplaceLineEndings(" ");
        return message.Length <= 240 ? message : message[..240];
    }

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException(
                "A runtime acceptance invariant failed.");
        }
    }

    private sealed class JsonRpcProcess
    {
        private readonly Process _process;

        public JsonRpcProcess(Process process)
        {
            _process = process;
        }

        public async Task<JsonElement> RequestAsync(
            int id,
            string method,
            object parameters)
        {
            await WriteRequestAsync(id, method, parameters);
            return await ReadResponseAsync(id);
        }

        public async Task<JsonElement> CancelThenRequestAsync(
            int cancelledId,
            string cancelledMethod,
            object cancelledParameters,
            int probeId,
            string probeMethod,
            object probeParameters)
        {
            await WriteRequestAsync(
                cancelledId,
                cancelledMethod,
                cancelledParameters);
            await NotifyAsync(
                "notifications/cancelled",
                new
                {
                    requestId = cancelledId,
                    reason = "runtime acceptance cancellation"
                });
            await WriteRequestAsync(probeId, probeMethod, probeParameters);
            return await ReadResponseAsync(probeId);
        }

        private Task WriteRequestAsync(
            int id,
            string method,
            object parameters) => WriteAsync(new
            {
                jsonrpc = "2.0",
                id,
                method,
                @params = parameters
            });

        private async Task<JsonElement> ReadResponseAsync(int id)
        {
            while (true)
            {
                var line = await _process.StandardOutput.ReadLineAsync()
                    .WaitAsync(ProcessTimeout);
                if (line is null)
                {
                    throw new InvalidOperationException(
                        "The MCP process closed stdout before responding.");
                }

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.TryGetProperty("id", out var responseId)
                    && responseId.ValueKind == JsonValueKind.Number
                    && responseId.GetInt32() == id)
                {
                    return root.Clone();
                }
            }
        }

        public Task<JsonElement> ToolAsync(
            int id,
            string name,
            object arguments) => RequestAsync(
                id,
                "tools/call",
                new { name, arguments });

        public Task NotifyAsync(string method, object parameters) =>
            WriteAsync(new
            {
                jsonrpc = "2.0",
                method,
                @params = parameters
            });

        private async Task WriteAsync(object value)
        {
            await _process.StandardInput.WriteLineAsync(
                JsonSerializer.Serialize(value, ExternalJson.Options));
            await _process.StandardInput.FlushAsync();
        }
    }

    private sealed record AcceptancePaths(
        string Root,
        string SelfTest,
        string SecureApi,
        string SampleTarget,
        string Mcp,
        string ProviderWorker,
        string EvaluationCli,
        string WeightProfile)
    {
        public static AcceptancePaths Resolve()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null
                && !Directory.Exists(Path.Combine(root.FullName, ".git")))
            {
                root = root.Parent;
            }

            if (root is null)
            {
                throw new InvalidOperationException(
                    "The repository root could not be resolved.");
            }

            string App(string project) => Path.Combine(
                root.FullName,
                "src",
                project,
                "bin",
                "Release",
                "net10.0-windows",
                project + ".exe");
            var secureOverride = Environment.GetEnvironmentVariable(
                "AGENTACCESS_ACCEPTANCE_SECURE_API_PATH");
            var mcpOverride = Environment.GetEnvironmentVariable(
                "AGENTACCESS_ACCEPTANCE_MCP_PATH");
            var workerOverride = Environment.GetEnvironmentVariable(
                "AGENTACCESS_ACCEPTANCE_PROVIDER_WORKER_PATH");
            var overrideCount = new[]
            {
                secureOverride,
                mcpOverride,
                workerOverride
            }.Count(value => !string.IsNullOrWhiteSpace(value));
            if (overrideCount is not (0 or 3))
            {
                throw new InvalidOperationException(
                    "Installed acceptance path overrides must be complete.");
            }

            var result = new AcceptancePaths(
                root.FullName,
                Environment.ProcessPath!,
                overrideCount == 0
                    ? App("AgentAccess.SecureApi")
                    : Path.GetFullPath(secureOverride!),
                App("AgentAccess.SampleTarget"),
                overrideCount == 0
                    ? App("AgentAccess.Mcp")
                    : Path.GetFullPath(mcpOverride!),
                overrideCount == 0
                    ? App("AgentAccess.Provider.Worker")
                    : Path.GetFullPath(workerOverride!),
                App("AgentAccess.Evaluation.Cli"),
                Path.Combine(
                    root.FullName,
                    "examples",
                    "semantic-score-profile.json"));
            foreach (var path in new[]
                {
                    result.SelfTest,
                    result.SecureApi,
                    result.SampleTarget,
                    result.Mcp,
                    result.ProviderWorker,
                    result.EvaluationCli,
                    result.WeightProfile
                })
            {
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException(
                        "A required Release acceptance executable is missing.");
                }
            }

            return result;
        }
    }

    private sealed record ToggleTarget(
        string ElementId,
        UiToggleState State,
        string Value);

    private sealed record EvaluationPass(
        EvaluationRunEvidence Evidence,
        EvaluationRunReport Report,
        string EvidencePath,
        string ReportPath,
        byte[] EvidenceBytes,
        byte[] ReportBytes);

    private sealed record ToolResult(
        int ExitCode,
        string StandardOutput,
        string StandardError);
}
