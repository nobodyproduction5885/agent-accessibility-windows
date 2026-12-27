using System.Diagnostics;
using System.Globalization;
using System.IO;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Windows;

namespace AgentAccess.Provider.Worker;

internal sealed class ActionWorkerClient
{
    private readonly string _packageDirectory;

    internal ActionWorkerClient(string? packageDirectory = null)
    {
        // Only the product constructor is used by ProviderWorkerHost. The
        // internal override supplies an owned package fixture to runtime tests.
        _packageDirectory = packageDirectory ?? AppContext.BaseDirectory;
    }

    internal async Task<UiActionResult> ExecuteAsync(
        UiActionRequest action, UiNativeActionBinding binding,
        long generation, string requestId, string registryToken,
        ActionWorkerSafetyMonitor safety, CancellationToken cancellationToken)
    {
        Process? child = null;
        KillOnCloseProcessJob? job = null;
        ActionWorkerPackageLease? package = null;
        var mayHaveExecuted = false;
        var result = Rejected(action, "PROVIDER_FAILURE");
        Task<bool>? stdout = null;
        Task<bool>? stderr = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ActionWorkerProtocol.StartupTimeout);
        var nonce = ActionWorkerProtocol.NewNonce();
        var pipeName = "agentaccess-action-" + Guid.NewGuid().ToString("N");
        using var pipe = ActionWorkerPipeFactory.Create(pipeName);
        try
        {
            safety.EnsureUnchanged();
            var witness = safety.Witness;
            var request = new ActionWorkerRequest(ActionWorkerProtocol.Version,
                action, binding, registryToken,
                new ActionWorkerWitness(witness.Foreground.ToInt64(), witness.PointerX, witness.PointerY),
                string.Empty);
            request = request with { Digest = ActionWorkerProtocol.Digest(request) };
            ActionWorkerProtocol.Validate(request);
            package = new ActionWorkerPackageLease(_packageDirectory);
            using var parent = Process.GetCurrentProcess();
            var parentStart = parent.StartTime.ToUniversalTime().Ticks;
            var start = new ProcessStartInfo(package.ExecutablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                WorkingDirectory = _packageDirectory
            };
            start.Environment.Clear();
            foreach (var name in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "DOTNET_ROOT", "DOTNET_ROOT_X64" })
            {
                if (Environment.GetEnvironmentVariable(name) is { } value)
                {
                    start.Environment[name] = value;
                }
            }
            foreach (var argument in new[]
            {
                "--pipe", pipeName, "--nonce", nonce,
                "--generation", generation.ToString(CultureInfo.InvariantCulture),
                "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                "--parent-start", parentStart.ToString(CultureInfo.InvariantCulture)
            }) start.ArgumentList.Add(argument);

            cancellationToken.ThrowIfCancellationRequested();
            child = Process.Start(start)
                ?? throw new InvalidOperationException("ACTION_WORKER_START_FAILED");
            child.StandardInput.Close();
            var childStart = child.StartTime.ToUniversalTime().Ticks;
            // No request is sent before job and launched-image verification.
            job = KillOnCloseProcessJob.Assign(child);
            stdout = ReadEmptyOutputAsync(child.StandardOutput.BaseStream, deadline.Token);
            stderr = ReadEmptyOutputAsync(child.StandardError.BaseStream, deadline.Token);
            package.VerifyLaunched(child, childStart);
            await pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
            ActionWorkerProcessIdentity.VerifyPeer(pipe, child.Id, server: true);
            package.VerifyLaunched(child, childStart);

            var helloEnvelope = await ProviderFrameCodec.ReadAsync(pipe,
                ActionWorkerProtocol.MaximumFrameBytes, deadline.Token).ConfigureAwait(false)
                ?? throw new IOException("ACTION_WORKER_DISCONNECTED");
            ActionWorkerProtocol.ValidateEnvelope(helloEnvelope, ProviderMessageKind.Hello,
                generation, nonce);
            var hello = ProviderJson.ReadPayload<ActionWorkerHello>(helloEnvelope);
            ActionWorkerProtocol.Require(hello.ProtocolVersion == ActionWorkerProtocol.Version
                && hello.ProductVersion == AgentAccessVersion.Product
                && hello.WorkerProcessId == child.Id && hello.WorkerStartTicks == childStart
                && hello.ParentProcessId == Environment.ProcessId && hello.ParentStartTicks == parentStart,
                "ACTION_WORKER_HANDSHAKE_INVALID");
            await ProviderFrameCodec.WriteAsync(pipe, ProviderEnvelope.Create(
                ProviderMessageKind.Ready, helloEnvelope.RequestId, generation, ProviderOperation.None,
                new ActionWorkerReady(ActionWorkerProtocol.Version, Environment.ProcessId, parentStart,
                    child.Id, childStart), nonce), ActionWorkerProtocol.MaximumFrameBytes,
                deadline.Token).ConfigureAwait(false);

            safety.EnsureUnchanged();
            package.VerifyLaunched(child, childStart);
            deadline.CancelAfter(ActionWorkerProtocol.ExecuteTimeout);
            await ProviderFrameCodec.WriteAsync(pipe, ProviderEnvelope.Create(
                ProviderMessageKind.Request, requestId, generation, ProviderOperation.ExecuteAction,
                request, nonce), ActionWorkerProtocol.MaximumFrameBytes, deadline.Token,
                onWriteStarting: () => mayHaveExecuted = true).ConfigureAwait(false);
            var response = await ProviderFrameCodec.ReadAsync(pipe,
                ActionWorkerProtocol.MaximumFrameBytes, deadline.Token).ConfigureAwait(false)
                ?? throw new IOException("ACTION_WORKER_REPLY_LOST");
            ActionWorkerProtocol.ValidateEnvelope(response, ProviderMessageKind.Response,
                generation, nonce, requestId);
            var payload = ProviderJson.ReadPayload<ActionWorkerResult>(response);
            ActionWorkerProtocol.ValidateResult(payload, request);
            deadline.CancelAfter(ActionWorkerProtocol.ShutdownTimeout);
            ActionWorkerProtocol.Require(await pipe.ReadAsync(new byte[1], deadline.Token)
                .ConfigureAwait(false) == 0, "ACTION_WORKER_EXTRA_REPLY");
            await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            ActionWorkerProtocol.Require(child.ExitCode == 0
                && await stdout.ConfigureAwait(false) && await stderr.ConfigureAwait(false),
                "ACTION_WORKER_EXIT_INVALID");
            safety.EnsureUnchanged();
            result = UiActionResultSafety.Redact(payload.Result);
        }
        catch (ForegroundSafetyException)
        {
            result = Rejected(action, "FOREGROUND_CHANGED");
        }
        catch (Exception)
        {
            // A write may have partially reached the worker even if its Task
            // failed or cancellation arrived. Never turn this into a retry.
            result = Rejected(action, mayHaveExecuted ? "ACTION_OUTCOME_UNKNOWN" : "PROVIDER_FAILURE");
        }
        finally
        {
            pipe.Dispose();
            job?.Dispose();
            if (child is not null)
            {
                try
                {
                    if (!child.HasExited)
                    {
                        child.Kill(entireProcessTree: true);
                    }
                    await child.WaitForExitAsync(CancellationToken.None)
                        .WaitAsync(ActionWorkerProtocol.ShutdownTimeout).ConfigureAwait(false);
                }
                finally
                {
                    child.Dispose();
                    package?.Dispose();
                }
            }
            else
            {
                package?.Dispose();
            }
            foreach (var output in new[] { stdout, stderr })
            {
                if (output is null) continue;
                try { await output.WaitAsync(ActionWorkerProtocol.ShutdownTimeout).ConfigureAwait(false); }
                catch (Exception) { /* The process is already physically closed. */ }
            }
        }

        try { safety.EnsureUnchanged(); }
        catch (ForegroundSafetyException) { result = Rejected(action, "FOREGROUND_CHANGED"); }
        catch (ActionWorkerPointerException)
        {
            result = Rejected(action, mayHaveExecuted ? "ACTION_OUTCOME_UNKNOWN" : "PROVIDER_FAILURE");
        }
        return result;
    }

    private static async Task<bool> ReadEmptyOutputAsync(Stream stream, CancellationToken cancellationToken)
    {
        // A single unexpected byte is enough; never collect provider text.
        return await stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false) == 0;
    }

    private static UiActionResult Rejected(UiActionRequest action, string code) =>
        UiActionResultSafety.Redact(new UiActionResult(false, action.SnapshotId,
            action.ElementId, action.Action, string.Empty, code));
}
