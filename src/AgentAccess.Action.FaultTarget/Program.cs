using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Windows;

// Test-only package; no fault selectors are present in the production worker.
try
{
    var values = args.Chunk(2).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
    var generation = long.Parse(values["--generation"], CultureInfo.InvariantCulture);
    var nonce = values["--nonce"];
    var mode = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "action-worker-fault.txt")).Trim();
    using var self = Process.GetCurrentProcess();
    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "action-worker-starts.txt"),
        Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + " "
        + self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + "\n");
    using var pipe = new NamedPipeClientStream(".", values["--pipe"], PipeDirection.InOut, PipeOptions.Asynchronous);
    await pipe.ConnectAsync(5000);
    await ProviderFrameCodec.WriteAsync(pipe, ProviderEnvelope.Create(
        ProviderMessageKind.Hello, "hello", generation, ProviderOperation.None,
        new ActionWorkerHello(ActionWorkerProtocol.Version, AgentAccessVersion.Product,
            Environment.ProcessId, self.StartTime.ToUniversalTime().Ticks,
            int.Parse(values["--parent-pid"], CultureInfo.InvariantCulture),
            long.Parse(values["--parent-start"], CultureInfo.InvariantCulture)),
        mode == "bad-nonce" ? new string('0', 64) : nonce), ActionWorkerProtocol.MaximumFrameBytes);
    _ = await ProviderFrameCodec.ReadAsync(pipe, ActionWorkerProtocol.MaximumFrameBytes);
    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "action-worker-ready.txt"), "ready\n");
    var envelope = await ProviderFrameCodec.ReadAsync(pipe, ActionWorkerProtocol.MaximumFrameBytes);
    if (envelope is null) return;
    var request = ProviderJson.ReadPayload<ActionWorkerRequest>(envelope);
    ActionWorkerProtocol.Validate(request);
    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "action-worker-executes.txt"), "execute\n");
    if (mode == "hang") { await Task.Delay(TimeSpan.FromMinutes(10)); return; }
    if (mode == "crash") { Environment.ExitCode = 7; return; }
    if (mode == "lost-reply") { Environment.ExitCode = 8; return; }
    UiActionResult result;
    if (mode == "native-lost-reply")
    {
        using var target = Process.GetProcessById(request.Binding.ProcessId);
        if (target.ProcessName is not ("AgentAccess.SampleTarget" or "AgentPersonalController.TestFixture"))
            throw new InvalidOperationException("Synthetic target required.");
        using var executor = new UiaOperationExecutor();
        result = await executor.ExecuteAsync(() => new BackgroundSafeUiaActionClient().Execute(request.Action, request.Binding));
        if (!result.Succeeded) throw new InvalidOperationException("Synthetic native dispatch failed.");
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "action-worker-native-dispatches.txt"), "dispatch\n");
        Environment.ExitCode = 8;
        return;
    }
    result = UiActionResultSafety.Redact(new UiActionResult(false, request.Action.SnapshotId,
        request.Action.ElementId, request.Action.Action, "", mode == "foreground" ? "FOREGROUND_CHANGED" : "PROVIDER_FAILURE"));
    var response = ProviderEnvelope.Create(ProviderMessageKind.Response,
        mode == "bad-correlation" ? "wrong" : envelope.RequestId,
        mode == "bad-generation" ? generation + 1 : generation, ProviderOperation.ExecuteAction,
        new ActionWorkerResult(ActionWorkerProtocol.Version, request.Digest, result, true, 1), nonce);
    if (mode is "oversized" or "corrupt" or "duplicate")
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(response, ProviderJson.CreateOptions());
        if (mode == "duplicate") data = System.Text.Encoding.UTF8.GetBytes(
            System.Text.Encoding.UTF8.GetString(data).Replace("\"schemaVersion\":", "\"schemaVersion\":\"1.0\",\"schemaVersion\":", StringComparison.Ordinal));
        var header = new byte[ProviderProtocolConstants.HeaderLength];
        BinaryPrimitives.WriteUInt32LittleEndian(header, mode == "corrupt" ? 0 : ProviderProtocolConstants.FrameMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), ProviderProtocolConstants.FrameVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), mode == "oversized" ? ActionWorkerProtocol.MaximumFrameBytes + 1 : data.Length);
        await pipe.WriteAsync(header);
        if (mode != "oversized") await pipe.WriteAsync(data);
        await pipe.FlushAsync();
        return;
    }
    await ProviderFrameCodec.WriteAsync(pipe, response, ActionWorkerProtocol.MaximumFrameBytes);
}
catch { Environment.ExitCode = 1; }
