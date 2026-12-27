using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Windows;

namespace AgentAccess.Action.Worker;

internal static class ActionWorkerHost
{
    internal static async Task RunAsync(string[] args)
    {
        var options = Parse(args);
        using var parent = Process.GetProcessById(options.ParentId);
        ActionWorkerProtocol.Require(parent.StartTime.ToUniversalTime().Ticks == options.ParentStart,
            "ACTION_WORKER_PARENT_INVALID");
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var watchdog = lifetime.Token.Register(() => Environment.Exit(2));
        var parentWatch = WatchParentAsync(parent, lifetime.Token);
        try
        {
            using var pipe = new NamedPipeClientStream(".", options.Pipe,
                PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            deadline.CancelAfter(ActionWorkerProtocol.StartupTimeout);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            ActionWorkerProcessIdentity.VerifyPeer(pipe, options.ParentId, server: false);
            using var self = Process.GetCurrentProcess();
            var startTicks = self.StartTime.ToUniversalTime().Ticks;
            var helloId = ProviderRequestId.New();
            await ProviderFrameCodec.WriteAsync(pipe, ProviderEnvelope.Create(
                ProviderMessageKind.Hello, helloId, options.Generation, ProviderOperation.None,
                new ActionWorkerHello(ActionWorkerProtocol.Version, AgentAccessVersion.Product,
                    Environment.ProcessId, startTicks, options.ParentId, options.ParentStart),
                options.Nonce), ActionWorkerProtocol.MaximumFrameBytes, deadline.Token).ConfigureAwait(false);
            var readyEnvelope = await ProviderFrameCodec.ReadAsync(pipe,
                ActionWorkerProtocol.MaximumFrameBytes, deadline.Token).ConfigureAwait(false)
                ?? throw new IOException("ACTION_WORKER_DISCONNECTED");
            ActionWorkerProtocol.ValidateEnvelope(readyEnvelope, ProviderMessageKind.Ready,
                options.Generation, options.Nonce, helloId);
            var ready = ProviderJson.ReadPayload<ActionWorkerReady>(readyEnvelope);
            ActionWorkerProtocol.Require(ready.ProtocolVersion == ActionWorkerProtocol.Version
                && ready.ParentProcessId == options.ParentId && ready.ParentStartTicks == options.ParentStart
                && ready.WorkerProcessId == Environment.ProcessId && ready.WorkerStartTicks == startTicks,
                "ACTION_WORKER_READY_INVALID");
            var envelope = await ProviderFrameCodec.ReadAsync(pipe,
                ActionWorkerProtocol.MaximumFrameBytes, deadline.Token).ConfigureAwait(false)
                ?? throw new IOException("ACTION_WORKER_DISCONNECTED");
            ActionWorkerProtocol.ValidateEnvelope(envelope, ProviderMessageKind.Request,
                options.Generation, options.Nonce);
            var request = ProviderJson.ReadPayload<ActionWorkerRequest>(envelope);
            ActionWorkerProtocol.Validate(request);
            deadline.CancelAfter(ActionWorkerProtocol.ExecuteTimeout);
            var timer = Stopwatch.StartNew();
            UiActionResult result;
            using (var safety = new ActionWorkerSafetyMonitor(new DesktopSafetyObservation(
                new IntPtr(request.Witness.ForegroundWindow), request.Witness.PointerX, request.Witness.PointerY)))
            using (var executor = new UiaOperationExecutor())
            {
                try
                {
                    safety.EnsureUnchanged();
                    result = await executor.ExecuteAsync(() =>
                        new BackgroundSafeUiaActionClient().Execute(request.Action, request.Binding),
                        deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
                    safety.EnsureUnchanged();
                }
                catch (ForegroundSafetyException)
                {
                    result = Failure(request.Action, "FOREGROUND_CHANGED");
                }
                catch (Exception)
                {
                    result = Failure(request.Action, "ACTION_OUTCOME_UNKNOWN");
                }
            }
            var reply = new ActionWorkerResult(ActionWorkerProtocol.Version, request.Digest,
                UiActionResultSafety.Redact(result), RegistryConsumed: true, timer.Elapsed.TotalMilliseconds);
            await ProviderFrameCodec.WriteAsync(pipe, ProviderEnvelope.Create(
                ProviderMessageKind.Response, envelope.RequestId, options.Generation,
                ProviderOperation.ExecuteAction, reply, options.Nonce),
                ActionWorkerProtocol.MaximumFrameBytes, deadline.Token).ConfigureAwait(false);
            // Exactly one request: the pipe closes and the process exits.
        }
        finally
        {
            watchdog.Dispose();
            lifetime.Cancel();
            try { await parentWatch.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private static async Task WatchParentAsync(Process parent, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (parent.HasExited) Environment.Exit(3);
            await Task.Delay(100, token).ConfigureAwait(false);
        }
    }

    private static UiActionResult Failure(UiActionRequest action, string code) =>
        new(false, action.SnapshotId, action.ElementId, action.Action, string.Empty, code);

    private static Options Parse(string[] args)
    {
        ActionWorkerProtocol.Require(args.Length == 10, "ACTION_WORKER_BOOTSTRAP_INVALID");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index += 2)
        {
            ActionWorkerProtocol.Require(values.TryAdd(args[index], args[index + 1]),
                "ACTION_WORKER_BOOTSTRAP_INVALID");
        }
        ActionWorkerProtocol.Require(values.Count == 5
            && values.Keys.All(key => key is "--pipe" or "--nonce" or "--generation"
                or "--parent-pid" or "--parent-start"), "ACTION_WORKER_BOOTSTRAP_INVALID");
        var pipe = values["--pipe"];
        ActionWorkerProtocol.Require(pipe.StartsWith("agentaccess-action-", StringComparison.Ordinal)
            && pipe.Length == 51 && pipe[19..].All(Uri.IsHexDigit)
            && ActionWorkerProtocol.IsDigest(values["--nonce"]), "ACTION_WORKER_BOOTSTRAP_INVALID");
        var generation = long.Parse(values["--generation"], NumberStyles.None, CultureInfo.InvariantCulture);
        var parent = int.Parse(values["--parent-pid"], NumberStyles.None, CultureInfo.InvariantCulture);
        var start = long.Parse(values["--parent-start"], NumberStyles.None, CultureInfo.InvariantCulture);
        ActionWorkerProtocol.Require(generation > 0 && parent > 0 && start > 0,
            "ACTION_WORKER_BOOTSTRAP_INVALID");
        return new Options(pipe, values["--nonce"], generation, parent, start);
    }

    private sealed record Options(string Pipe, string Nonce, long Generation, int ParentId, long ParentStart);
}
