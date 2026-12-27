using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Provider.Supervisor;

internal static class BackgroundProviderRedaction
{
    internal static async Task RunChildAsync(string faultWorker)
    {
        try
        {
            Environment.SetEnvironmentVariable("AGENTACCESS_PROVIDER_FAULT_MODE", "rawactionfailure");
            var options = new ProviderSupervisorOptions(faultWorker,
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3),
                TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(4),
                ProviderProtocolConstants.DefaultMaxFrameBytes, 0, TimeSpan.FromMinutes(1),
                TimeSpan.Zero, TimeSpan.Zero);
            await using var supervisor = new ProviderSupervisor(options);
            var snapshot = await supervisor.CaptureWindowAsync(42);
            var result = await supervisor.ExecuteAsync(new UiActionRequest(
                snapshot.Id, snapshot.Elements[0].Id, UiActionKind.Invoke, Confirmed: true));
            var json = JsonSerializer.Serialize(result);
            if (result.Succeeded || result.ErrorCode != "PROVIDER_FAILURE"
                || json.Contains("SYNTHETIC_PRIVATE", StringComparison.Ordinal))
                throw new InvalidOperationException("Provider diagnostic redaction failed.");
            Console.WriteLine("PASS provider result and code redacted");
        }
        catch
        {
            Console.Error.WriteLine("FAIL isolated redaction probe");
            Environment.ExitCode = 1;
        }
        finally { Environment.SetEnvironmentVariable("AGENTACCESS_PROVIDER_FAULT_MODE", null); }
    }

    internal static async Task VerifyAsync(string faultWorker)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("--redaction-probe");
        info.ArgumentList.Add(faultWorker);
        using var child = Process.Start(info)
            ?? throw new InvalidOperationException("Redaction fixture launch failed.");
        var stdoutTask = child.StandardOutput.ReadToEndAsync();
        var stderrTask = child.StandardError.ReadToEndAsync();
        try
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            throw;
        }
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (child.ExitCode != 0 || stderr.Length != 0
            || stdout.Trim() != "PASS provider result and code redacted")
            throw new InvalidOperationException("Provider diagnostics escaped or redaction probe failed.");
    }
}
