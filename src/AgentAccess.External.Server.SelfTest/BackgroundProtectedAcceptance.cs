using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Credentials;
using AgentAccess.Credentials.Windows;
using AgentAccess.External.Client;
using AgentAccess.External.Protocol;
using AgentAccess.Installation.Contracts;
using AgentAccess.Provider.Supervisor;
using AgentAccess.Windows;

internal static partial class ExternalRuntimeAcceptance
{
    internal static async Task<int> RunBackgroundOnlyAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "agentaccess-background-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Process? sample = null;
        try
        {
            var paths = AcceptancePaths.Resolve();
            var baseline = RelevantProcessIds(paths);
            sample = StartProcess(paths.SampleTarget, root);
            var handle = await WaitForWindowAsync(sample);
            await RunBackgroundProtectedAcceptanceAsync(paths, root, handle);
            await StopProcessAsync(sample);
            sample = null;
            await AssertNoNewOwnedProcessAsync(paths, baseline);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL protected background acceptance: {BoundedMessage(ex)}");
            return 1;
        }
        finally
        {
            await StopProcessAsync(sample);
            await DeleteBackgroundTemporaryTreeAsync(root);
        }
    }

    private const string ProviderPrivateSentinel = "SYNTHETIC_PRIVATE_UI_VALUE_PATH_TITLE_SECRET";

    private static ProviderSupervisorOptions BackgroundProviderOptions(string path) =>
        new(path, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(8),
            TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(8),
            AgentAccess.Provider.Protocol.ProviderProtocolConstants.DefaultMaxFrameBytes,
            3, TimeSpan.FromMinutes(1), TimeSpan.Zero, TimeSpan.Zero);

    private static async Task DeleteBackgroundTemporaryTreeAsync(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var leaf = Path.GetFileName(full);
        var parent = Path.GetFileName(Path.GetDirectoryName(full));
        Require(full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
            && (leaf.StartsWith("agentaccess-background-", StringComparison.Ordinal)
                || (leaf == "background-protected" && parent is not null
                    && (parent.StartsWith("agentaccess-background-", StringComparison.Ordinal)
                        || parent.StartsWith("agentaccess-v05-runtime-", StringComparison.Ordinal)))));
        for (var attempt = 0; ; attempt++)
        {
            try { if (Directory.Exists(full)) Directory.Delete(full, recursive: true); return; }
            catch (IOException) when (attempt < 29) { await Task.Delay(100); }
        }
    }

    private static async Task RunBackgroundProtectedAcceptanceAsync(
        AcceptancePaths paths, string temporaryRoot, long targetHandle)
    {
        var root = Path.Combine(temporaryRoot, "background-protected");
        Directory.CreateDirectory(root);
        var stagedDirectory = Path.Combine(root, "fixed-test-host");
        Directory.CreateDirectory(stagedDirectory);
        // A disposable copy of the existing host runs only the fixed FaultTarget.
        // Installed/build product files and product worker selection are unchanged.
        var sourceDirectory = Path.GetDirectoryName(paths.SecureApi)!;
        foreach (var file in Directory.GetFiles(sourceDirectory))
            File.Copy(file, Path.Combine(stagedDirectory, Path.GetFileName(file)));
        var faultDirectory = Path.Combine(paths.Root, "src", "AgentAccess.Provider.FaultTarget",
            "bin", "Release", "net10.0-windows");
        foreach (var suffix in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
            File.Copy(Path.Combine(faultDirectory, "AgentAccess.Provider.Worker" + suffix),
                Path.Combine(stagedDirectory, "AgentAccess.Provider.Worker" + suffix), overwrite: true);
        var stagedHost = Path.Combine(stagedDirectory, "AgentAccess.SecureApi.exe");
        Process? witness = null;
        try
        {
            witness = StartProcess(paths.SampleTarget, temporaryRoot,
                arguments: new[] { "--foreground-witness" });
            var witnessHandle = await WaitForWindowAsync(witness);
            await using (var stage = new ProviderSupervisor(BackgroundProviderOptions(paths.ProviderWorker)))
            {
                UiSnapshot? snapshot = null;
                UiElement? anchor = null;
                for (var attempt = 0; attempt < 60 && anchor is null; attempt++)
                {
                    snapshot = await stage.CaptureWindowAsync(witnessHandle);
                    anchor = snapshot.Elements.SingleOrDefault(e => e.AutomationId == "ForegroundWitnessAnchor");
                    if (anchor is null) await Task.Delay(50);
                }
                Require(anchor is not null && snapshot!.Window.ProcessId == witness.Id);
                var focus = await stage.ExecuteAsync(new UiActionRequest(
                    snapshot!.Id, anchor!.Id, UiActionKind.Focus, Confirmed: true));
                Require(focus.Succeeded);
            }
            await Task.Delay(300);
            Require(DesktopSafetyObservation.ReadForeground().ToInt64() == witnessHandle);
            using var foreground = new ForegroundMutationMonitor(DesktopSafetyObservation.ReadForeground);
            foreach (var mode in new[] { "nativeunknown", "nativerawfailure" })
            {
                foreach (var surface in new[] { "http", "gateway", "mcp", "evaluation" })
                {
                    Console.WriteLine($"BEGIN protected {mode} {surface}");
                    var desktop = DesktopSafetyObservation.Capture();
                    void CheckDesktop(string phase)
                    {
                        try
                        {
                            foreground.EnsureUnchanged();
                            Require(desktop == DesktopSafetyObservation.Capture());
                        }
                        catch (Exception ex)
                        {
                            var current = DesktopSafetyObservation.Capture();
                            throw new InvalidOperationException(
                                $"Desktop preservation failed at {mode}/{surface}/{phase}; "
                                + $"foregroundEqual={desktop.Foreground == current.Foreground} "
                                + $"pointerEqual={desktop.PointerX == current.PointerX && desktop.PointerY == current.PointerY} "
                                + $"monitorFailure={ex.GetType().Name}.", ex);
                        }
                    }
                    CheckDesktop("before-setup");
                    await RunBackgroundProtectedCaseAsync(paths, root, stagedHost, targetHandle, mode, surface, CheckDesktop);
                    CheckDesktop("after-cleanup");
                    Console.WriteLine($"PASS protected {mode} {surface}: redacted=True foregroundEqual=True pointerEqual=True");
                }
            }
        }
        finally
        {
            await StopProcessAsync(witness);
            await DeleteBackgroundTemporaryTreeAsync(root);
        }
        Console.WriteLine("PASS protected background failures: 8/8 cases; exact temporary host and credentials removed");
    }

    private static async Task RunBackgroundProtectedCaseAsync(AcceptancePaths paths,
        string root, string stagedHost, long targetHandle, string mode, string surface, Action<string> checkDesktop)
    {
        var caseRoot = Path.Combine(root, mode + "-" + surface);
        Directory.CreateDirectory(caseRoot);
        var auditPath = Path.Combine(caseRoot, "audit.jsonl");
        var authorization = new AgentAccessAuthorizationService(
            new JsonAuthorizationStore(Path.Combine(caseRoot, "authorization.json")));
        var owner = authorization.BootstrapOwner("Synthetic protected failure owner");
        var mcpCredential = authorization.CreateClient(new CreateAgentAccessClientRequest("Synthetic MCP failure"));
        var evaluationCredential = authorization.CreateClient(new CreateAgentAccessClientRequest("Synthetic evaluation failure"));
        foreach (var credential in new[] { mcpCredential, evaluationCredential })
            authorization.CreateGrant(new CreateAgentAccessGrantRequest(credential.ClientId,
                AuthorizationEffect.Allow, AgentAccessCapability.All, new AgentAccessScope(), ApprovalRequirement.None));
        foreach (var (credential, executable) in new[]
        {
            (owner, paths.SelfTest), (mcpCredential, paths.Mcp), (evaluationCredential, paths.EvaluationCli)
        })
            authorization.CreateWindowsIdentityBinding(new CreateAgentAccessWindowsIdentityBindingRequest(
                credential.ClientId, CurrentUserSid(), executable, Sha256(executable)));
        var vault = new WindowsCredentialVault();
        var targets = new List<string>();
        Process? host = null;
        Task<string>? hostOutput = null;
        Task<string>? hostError = null;
        try
        {
            foreach (var credential in new[] { mcpCredential, evaluationCredential })
            {
                var target = AgentAccessCredentialTargetPolicy.TargetForClient(credential.ClientId);
                targets.Add(target);
                var secret = Encoding.UTF8.GetBytes(credential.Secret);
                try
                {
                    await vault.WriteAsync(new CredentialDescriptor(target, credential.ClientId,
                        "Synthetic protected background acceptance", DateTimeOffset.UtcNow), secret);
                }
                finally { CryptographicOperations.ZeroMemory(secret); }
            }
            var port = FindLoopbackPort();
            var pipe = "agentaccess-background-" + Guid.NewGuid().ToString("N");
            host = StartProcess(stagedHost, caseRoot, new Dictionary<string, string>
            {
                ["AGENTACCESS_SECURE_URLS"] = $"http://127.0.0.1:{port}",
                ["AGENTACCESS_AUTH_STORE"] = Path.Combine(caseRoot, "authorization.json"),
                ["AGENTACCESS_AUDIT_PATH"] = auditPath,
                ["AGENTACCESS_SECURE_ENABLE_ACTIONS"] = "1",
                ["AGENTACCESS_EXTERNAL_PIPE_ENABLED"] = "1",
                ["AGENTACCESS_EXTERNAL_PIPE_NAME"] = pipe,
                ["AGENTACCESS_EXTERNAL_ENABLE_ACTIONS"] = "1",
                ["AGENTACCESS_PROVIDER_FAULT_MODE"] = mode,
                ["DOTNET_ENVIRONMENT"] = "Production",
                ["ASPNETCORE_ENVIRONMENT"] = "Production"
            });
            hostOutput = host.StandardOutput.ReadToEndAsync();
            hostError = host.StandardError.ReadToEndAsync();
            await WaitForHealthAsync(port, host);
            checkDesktop("host-ready");
            var expectedCode = mode == "nativeunknown" ? "ACTION_OUTCOME_UNKNOWN" : "PROVIDER_FAILURE";
            var secrets = new[] { owner.Secret, mcpCredential.Secret, evaluationCredential.Secret };
            if (surface == "evaluation")
            {
                await RunBackgroundEvaluationAsync(paths, caseRoot, pipe, stagedHost,
                    evaluationCredential, targets[1], auditPath, expectedCode, secrets);
            }
            else
            {
                await using var gateway = NewClient(pipe, stagedHost, owner);
                await gateway.ConnectAsync();
                var captured = await ExpectStatusAsync(gateway, ExternalOperation.SnapshotCaptureHandle,
                    new { nativeWindowHandle = targetHandle }, 200);
                checkDesktop("captured");
                var snapshot = captured.Body.GetProperty("snapshot");
                AssertBackgroundRedacted(snapshot.GetRawText(), secrets);
                var target = snapshot.GetProperty("elements").EnumerateArray()
                    .Single(element => element.GetProperty("automationId").GetString() == "RunAction");
                var snapshotId = snapshot.GetProperty("id").GetString()!;
                var elementId = target.GetProperty("id").GetString()!;
                var action = new SecureUiActionRequest(new UiActionRequest(
                    snapshotId, elementId, UiActionKind.Invoke, Confirmed: true));
                var before = await ReadBackgroundProgressAsync(paths.ProviderWorker, targetHandle);
                checkDesktop("before-action");
                const string key = "protected-unknown-replay-0001";
                string first;
                string replay;
                string actionClient;
                if (surface == "http")
                {
                    first = await SendBackgroundHttpAsync(port, owner, action, key);
                    replay = await SendBackgroundHttpAsync(port, owner, action, key);
                    actionClient = owner.ClientId;
                }
                else if (surface == "gateway")
                {
                    first = (await ExpectStatusAsync(gateway, ExternalOperation.ActionExecute, action, key, 422)).Body.GetRawText();
                    replay = (await ExpectStatusAsync(gateway, ExternalOperation.ActionExecute, action, key, 422)).Body.GetRawText();
                    actionClient = owner.ClientId;
                }
                else
                {
                    (first, replay) = await SendBackgroundMcpAsync(paths, caseRoot, pipe, stagedHost,
                        mcpCredential, targets[0], snapshotId, elementId, key, secrets);
                    actionClient = mcpCredential.ClientId;
                }
                checkDesktop("after-action-and-replay");
                AssertBackgroundRedacted(first, secrets);
                AssertBackgroundRedacted(replay, secrets);
                Require(first == replay);
                using var response = JsonDocument.Parse(first);
                Require(response.RootElement.GetProperty("result").GetProperty("errorCode").GetString() == expectedCode);
                var after = await ReadBackgroundProgressAsync(paths.ProviderWorker, targetHandle);
                Require(after == before + (mode == "nativeunknown" ? 25 : 0));
                checkDesktop("after-postcondition");
                await RequireBackgroundAuditAsync(auditPath, actionClient, replayExpected: true);
                // A new idempotency key must not revive the original consumed registry.
                if (surface != "mcp")
                    await ExpectStatusAsync(gateway, ExternalOperation.ActionExecute, action,
                        "must-not-redispatch-0002", 403, 409, 422, 503);
                Require(await ReadBackgroundProgressAsync(paths.ProviderWorker, targetHandle) == after);
                Console.WriteLine($"PASS protected {surface} replay: identicalResponse=True nativeDispatches={(mode == "nativeunknown" ? 1 : 0)} newKeyCannotRedispatch=True");
            }
            AssertBackgroundRedacted(await File.ReadAllTextAsync(auditPath), secrets);
            Require(!(await File.ReadAllTextAsync(auditPath)).Contains(caseRoot, StringComparison.OrdinalIgnoreCase));
            checkDesktop("before-host-stop");
            host.Kill(entireProcessTree: true);
            await host.WaitForExitAsync().WaitAsync(ProcessTimeout);
            AssertBackgroundRedacted(await hostOutput, secrets);
            AssertBackgroundRedacted(await hostError, secrets);
            host.Dispose();
            host = null;
            checkDesktop("after-host-stop");
        }
        finally
        {
            await StopProcessAsync(host);
            foreach (var target in targets)
            {
                await vault.DeleteAsync(target);
                using var remaining = await vault.ReadAsync(target);
                Require(remaining is null);
            }
        }
    }

    private static async Task<double> ReadBackgroundProgressAsync(string worker, long handle)
    {
        await using var reader = new ProviderSupervisor(BackgroundProviderOptions(worker));
        var snapshot = await reader.CaptureObservationWindowAsync(handle);
        Require(reader.CurrentSnapshotId is null);
        return snapshot.Elements.Single(e => e.AutomationId == "Progress").State.RangeValue!.Value;
    }

    private static void AssertBackgroundRedacted(string text, IReadOnlyList<string> secrets)
    {
        Require(!text.Contains(ProviderPrivateSentinel, StringComparison.Ordinal));
        Require(!text.Contains("synthetic-secret", StringComparison.Ordinal));
        foreach (var secret in secrets) Require(!text.Contains(secret, StringComparison.Ordinal));
    }

    private static async Task RequireBackgroundAuditAsync(string path, string clientId, bool replayExpected)
    {
        IReadOnlyList<AgentAccessAuditEvent> events = [];
        for (var attempt = 0; attempt < 60; attempt++)
        {
            events = ReadEvaluationActionAudits(path, clientId);
            if (events.Count >= (replayExpected ? 2 : 1)) break;
            await Task.Delay(50);
        }
        Require(events.Count(e => e.Outcome == AuthorizationAuditOutcome.Failed) == 1);
        Require(events.Count(e => e.Outcome == AuthorizationAuditOutcome.Succeeded) == 0);
        Require(events.Count(e => e.Outcome == AuthorizationAuditOutcome.Replayed) == (replayExpected ? 1 : 0));
        Require(events.Where(e => e.Outcome is AuthorizationAuditOutcome.Failed or AuthorizationAuditOutcome.Replayed)
            .Select(e => e.IdempotencyKeyHash).Distinct(StringComparer.Ordinal).Count() == 1);
    }
}
