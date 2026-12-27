using System.Net;
using System.Text;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;
using AgentAccess.External.Protocol;

internal static partial class ExternalRuntimeAcceptance
{
    private static async Task<string> SendBackgroundHttpAsync(int port,
        AgentAccessIssuedCredential credential, SecureUiActionRequest action, string key)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/v1/actions");
        request.Headers.Add("X-AgentAccess-Client-Id", credential.ClientId);
        request.Headers.Add("X-AgentAccess-Client-Secret", credential.Secret);
        request.Headers.Add("Idempotency-Key", key);
        request.Content = new StringContent(JsonSerializer.Serialize(action, ExternalJson.Options),
            Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        Require(response.StatusCode == HttpStatusCode.UnprocessableEntity);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<(string First, string Replay)> SendBackgroundMcpAsync(
        AcceptancePaths paths, string directory, string pipe, string host,
        AgentAccessIssuedCredential credential, string credentialTarget,
        string snapshotId, string elementId, string key, IReadOnlyList<string> secrets)
    {
        var environment = McpEnvironment(pipe, credential, host, enableActions: true);
        environment["AGENTACCESS_MCP_CLIENT_SECRET"] = string.Empty;
        environment["AGENTACCESS_MCP_CREDENTIAL_TARGET"] = credentialTarget;
        using var process = StartProcess(paths.Mcp, directory, environment, redirectInput: true);
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            var rpc = new JsonRpcProcess(process);
            await rpc.RequestAsync(1, "initialize", new
            {
                protocolVersion = "2025-11-25",
                capabilities = new { },
                clientInfo = new { name = "synthetic-background-failure", version = "0.8" }
            });
            await rpc.NotifyAsync("notifications/initialized", new { });
            object Arguments(string idempotencyKey) => new Dictionary<string, object?>
            {
                ["snapshotId"] = snapshotId,
                ["elementId"] = elementId,
                ["action"] = "invoke",
                ["value"] = null,
                ["confirmed"] = true,
                ["idempotencyKey"] = idempotencyKey
            };
            string FailureBody(JsonElement response)
            {
                AssertBackgroundRedacted(response.GetRawText(), secrets);
                Require(!response.TryGetProperty("error", out _));
                var text = response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                using var outer = JsonDocument.Parse(text);
                Require(outer.RootElement.GetProperty("statusCode").GetInt32() == 422);
                return outer.RootElement.GetProperty("body").GetRawText();
            }
            var first = FailureBody(await rpc.ToolAsync(2, "agent_action_execute", Arguments(key)));
            var replay = FailureBody(await rpc.ToolAsync(3, "agent_action_execute", Arguments(key)));
            var stale = await rpc.ToolAsync(4, "agent_action_execute", Arguments("must-not-redispatch-0002"));
            AssertBackgroundRedacted(stale.GetRawText(), secrets);
            var staleText = stale.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            using var staleGateway = JsonDocument.Parse(staleText);
            Require(staleGateway.RootElement.GetProperty("statusCode").GetInt32() is 403 or 409 or 422 or 503);
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(ProcessTimeout);
            Require(process.ExitCode == 0);
            AssertBackgroundRedacted(await error, secrets);
            return (first, replay);
        }
        finally { await StopProcessAsync(process); }
    }

    private static async Task RunBackgroundEvaluationAsync(AcceptancePaths paths,
        string directory, string pipe, string host, AgentAccessIssuedCredential credential,
        string credentialTarget, string auditPath, string expectedCode, IReadOnlyList<string> secrets)
    {
        var sha = await ReadSourceShaAsync(paths.Root);
        var plan = new EvaluationPlan(AgentAccessEvaluationVersion.Schema,
            "private-background-failure", "agentaccess-semantic-score-1", sha, null,
            DateTimeOffset.UtcNow, new EvaluationPrivacyPolicy(),
            new[] { new EvaluationScenarioPlan("sample-target-background-failure", "sample-target",
                null, ScenarioMutationPolicy.SampleTargetOnly, Enum.GetValues<AccessibilityDimension>(),
                MaximumElements: 1200, MaximumDurationMs: 60000) });
        EvaluationValidators.ValidatePlan(plan);
        var planPath = Path.Combine(directory, "plan.json");
        var evidencePath = Path.Combine(directory, "evidence.json");
        var scorePath = Path.Combine(directory, "score.json");
        await File.WriteAllBytesAsync(planPath, EvaluationJson.Serialize(plan, writeIndented: true));
        var environment = new Dictionary<string, string>
        {
            ["AGENTACCESS_EVALUATION_SOURCE_SHA"] = sha,
            ["AGENTACCESS_EVALUATION_PIPE_NAME"] = pipe,
            ["AGENTACCESS_EVALUATION_CLIENT_ID"] = credential.ClientId,
            ["AGENTACCESS_EVALUATION_CREDENTIAL_TARGET"] = credentialTarget,
            ["AGENTACCESS_EVALUATION_SERVER_EXECUTABLE"] = host,
            ["AGENTACCESS_EVALUATION_SERVER_SHA256"] = Sha256(host),
            ["AGENTACCESS_EVALUATION_REQUEST_TIMEOUT_SECONDS"] = "30"
        };
        var live = await RunToolAsync(paths.EvaluationCli, directory,
            new[] { "live", planPath, "background-failure", evidencePath }, environment, TimeSpan.FromMinutes(2));
        Require(live.ExitCode == 0);
        AssertBackgroundRedacted(live.StandardOutput + live.StandardError, secrets);
        var bytes = await ReadBoundedResultAsync(evidencePath);
        AssertBackgroundRedacted(Encoding.UTF8.GetString(bytes), secrets);
        RequirePrivacySafeDefaultOutput(bytes, directory);
        var evidence = EvaluationJson.Deserialize<EvaluationRunEvidence>(bytes);
        EvaluationValidators.ValidateRunEvidence(evidence);
        Require(evidence.Scenarios.Single().Action is
        { ActionsAttempted: 1, ActionsSucceeded: 0, ActionsVerified: 0 });
        await RequireBackgroundAuditAsync(auditPath, credential.ClientId, replayExpected: true);
        var events = ReadEvaluationActionAudits(auditPath, credential.ClientId);
        Require(events.Any(e => e.ErrorCode == expectedCode));
        var score = await RunToolAsync(paths.EvaluationCli, directory,
            new[] { "score", evidencePath, paths.WeightProfile, scorePath }, null, TimeSpan.FromMinutes(1));
        Require(score.ExitCode == 0);
        AssertBackgroundRedacted(score.StandardOutput + score.StandardError, secrets);
        AssertBackgroundRedacted(Encoding.UTF8.GetString(await ReadBoundedResultAsync(scorePath)), secrets);
        Console.WriteLine("PASS protected evaluation failure: oneAttempt=True sameKeyReplay=True noBlindRetry=True evidenceAndScoreRedacted=True");
    }
}
