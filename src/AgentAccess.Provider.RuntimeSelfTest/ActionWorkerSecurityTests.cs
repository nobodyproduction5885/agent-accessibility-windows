using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using AgentAccess.Core;
using AgentAccess.Provider.Worker;
using AgentAccess.Windows;
using Microsoft.Win32.SafeHandles;

internal static class ActionWorkerSecurityTests
{
    internal static async Task RunAsync()
    {
        await PipeBoundaryAsync();
        foreach (var mode in new[] { "bad-nonce", "bad-correlation", "bad-generation", "oversized", "corrupt", "duplicate", "crash", "lost-reply", "foreground", "hang", "cancel", "job-close" })
        {
            await RunFaultModeAsync(mode);
        }
        PackageLeaseRejectsMutation();
        await ParentDeathAsync();
    }

    internal static async Task RunPreflightAsync()
    {
        await PipeBoundaryAsync();
        await RunFaultModeAsync("bad-correlation");
    }

    private static async Task RunFaultModeAsync(string mode)
    {
        var root = CreatePackage(mode is "cancel" or "job-close" ? "hang" : mode);
        try
        {
            using var safety = new ActionWorkerSafetyMonitor();
            using var cancellation = new CancellationTokenSource();
            var task = ExecuteAsync(root.FullName, safety, cancellation.Token);
            if (mode is "cancel" or "job-close")
            {
                await WaitForExecuteAsync(root.FullName);
                if (mode == "cancel") cancellation.Cancel();
                else
                {
                    using var child = ReadOwnedChild(root.FullName);
                    using (KillOnCloseProcessJob.Assign(child)) { }
                }
            }
            var result = await task;
            var expected = mode == "bad-nonce" ? "PROVIDER_FAILURE"
                : mode == "foreground" ? "FOREGROUND_CHANGED" : "ACTION_OUTCOME_UNKNOWN";
            var starts = Path.Combine(root.FullName, "action-worker-starts.txt");
            var ready = Path.Combine(root.FullName, "action-worker-ready.txt");
            var executes = Path.Combine(root.FullName, "action-worker-executes.txt");
            var nativeDispatches = Path.Combine(root.FullName, "action-worker-native-dispatches.txt");
            var desktopSafety = "stable";
            try { safety.EnsureUnchanged(); }
            catch (ForegroundSafetyException) { desktopSafety = "foreground-changed"; }
            catch (ActionWorkerPointerException) { desktopSafety = "pointer-changed"; }
            var phase = $"started={File.Exists(starts)}; ready={File.Exists(ready)}; executeReceived={File.Exists(executes)}; nativeDispatch={File.Exists(nativeDispatches)}; desktop={desktopSafety}";
            Require(!result.Succeeded && result.ErrorCode == expected,
                $"Action-worker fault outcome did not remain conservative: mode={mode}; expected={expected}; actual={result.ErrorCode ?? "<null>"}; {phase}.");
            Require(!File.Exists(nativeDispatches),
                "A transport-only fault dispatched UIA.");
            Require(File.Exists(starts),
                $"Action worker did not start: mode={mode}; outcome={result.ErrorCode ?? "<null>"}; {phase}.");
            Require(File.ReadAllLines(starts).Length == 1,
                "Action worker was retried.");
            Require(!IsOwnedChildAlive(root.FullName), "Action worker survived terminal cleanup.");
            Console.WriteLine($"PASS one-shot action worker {mode}: bounded outcome, no retry, physical cleanup");
        }
        finally { DeleteOwnedPackage(root); }
    }

    private static async Task PipeBoundaryAsync()
    {
        var name = "agentaccess-action-" + Guid.NewGuid().ToString("N");
        using var pipe = ActionWorkerPipeFactory.Create(name);
        using var identity = WindowsIdentity.GetCurrent();
        var security = pipe.GetAccessControl();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
        Require(security.AreAccessRulesProtected && rules.Count == 1
            && rules[0] is PipeAccessRule rule && !rule.IsInherited
            && rule.AccessControlType == AccessControlType.Allow
            && rule.IdentityReference.Equals(identity.User), "Private pipe DACL drifted.");
        Require(GetHandleInformation(pipe.SafePipeHandle, out var flags) && (flags & 1) == 0,
            "Private pipe handle is inheritable.");
        Require(GetNamedPipeInfo(pipe.SafePipeHandle, out var mode, out _, out _, out var instances)
            && (mode & 4) == 0 && instances == 1, "Private pipe is not one-instance byte mode.");
        try
        {
            using var duplicate = ActionWorkerPipeFactory.Create(name);
            throw new InvalidOperationException("Private pipe allowed a second server instance.");
        }
        catch (System.ComponentModel.Win32Exception) { }
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Task.WhenAll(pipe.WaitForConnectionAsync(deadline.Token), client.ConnectAsync(deadline.Token));
        ActionWorkerProcessIdentity.VerifyPeer(pipe, Environment.ProcessId, server: true);
        ActionWorkerProcessIdentity.VerifyPeer(client, Environment.ProcessId, server: false);
        try
        {
            ActionWorkerProcessIdentity.VerifyPeer(pipe, Environment.ProcessId + 1, server: true);
            throw new InvalidOperationException("A wrong pipe peer identity was accepted.");
        }
        catch (InvalidOperationException error) when (error.Message == "ACTION_WORKER_PIPE_IDENTITY_INVALID") { }
        Console.WriteLine("PASS action worker protected DACL, non-inheritance, byte mode, exclusive instance and OS peer identity");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetHandleInformation(SafePipeHandle handle, out uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeInfo(SafePipeHandle pipe, out uint flags,
        out uint outBuffer, out uint inBuffer, out uint instances);

    internal static async Task RunParentHostAsync(string packageDirectory)
    {
        using var safety = new ActionWorkerSafetyMonitor();
        _ = await ExecuteAsync(packageDirectory, safety, CancellationToken.None);
    }

    private static Task<UiActionResult> ExecuteAsync(string packageDirectory,
        ActionWorkerSafetyMonitor safety, CancellationToken token) =>
        new ActionWorkerClient(packageDirectory).ExecuteAsync(
            new UiActionRequest("snapshot", "element", UiActionKind.SetValue, "synthetic", true),
            new UiNativeActionBinding(1, 1, 1, [1], [2]), 7, "request",
            new string('a', 64), safety, token);

    private static void PackageLeaseRejectsMutation()
    {
        var root = CreatePackage("crash");
        try
        {
            using var lease = new ActionWorkerPackageLease(root.FullName);
            try
            {
                using var file = new FileStream(Path.Combine(root.FullName, "AgentAccess.Action.Worker.dll"),
                    FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                throw new InvalidOperationException("A leased worker package remained writable.");
            }
            catch (IOException) { }
            using var current = Process.GetCurrentProcess();
            try
            {
                lease.VerifyLaunched(current, current.StartTime.ToUniversalTime().Ticks);
                throw new InvalidOperationException("The wrong launched image was accepted.");
            }
            catch (InvalidOperationException error) when (error.Message == "ACTION_WORKER_IMAGE_INVALID") { }
            Console.WriteLine("PASS action worker package denies replacement and rejects a different launched image");
        }
        finally { DeleteOwnedPackage(root); }
    }

    private static async Task ParentDeathAsync()
    {
        var root = CreatePackage("hang");
        Process? parent = null;
        Process? child = null;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath),
                "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add(typeof(ActionWorkerSecurityTests).Assembly.Location);
            }
            start.ArgumentList.Add("--action-parent-loss-host");
            start.ArgumentList.Add(root.FullName);
            parent = Process.Start(start) ?? throw new InvalidOperationException("Test parent unavailable.");
            await WaitForExecuteAsync(root.FullName);
            child = ReadOwnedChild(root.FullName);
            parent.Kill(entireProcessTree: false);
            await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Require(child.HasExited, "A child survived parent death.");
            Console.WriteLine("PASS action worker parent death closes the inherited lifetime through the kill-on-close job");
        }
        finally
        {
            foreach (var process in new[] { parent, child })
            {
                if (process is null) continue;
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
                process.Dispose();
            }
            DeleteOwnedPackage(root);
        }
    }

    private static async Task WaitForExecuteAsync(string root)
    {
        var path = Path.Combine(root, "action-worker-executes.txt");
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0) return;
            await Task.Delay(25);
        }
        throw new InvalidOperationException("Owned action worker did not receive Execute.");
    }

    private static DirectoryInfo CreatePackage(string mode)
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../AgentAccess.Action.FaultTarget/bin/Release/net10.0-windows"));
        var root = Directory.CreateTempSubdirectory("agentaccess-action-worker-");
        foreach (var file in Directory.EnumerateFiles(source))
        {
            if (Path.GetExtension(file) is ".exe" or ".dll" or ".json")
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
        }
        File.WriteAllText(Path.Combine(root.FullName, "action-worker-fault.txt"), mode);
        return root;
    }

    private static Process ReadOwnedChild(string root)
    {
        var values = File.ReadAllLines(Path.Combine(root, "action-worker-starts.txt")).Single().Split(' ');
        var process = Process.GetProcessById(int.Parse(values[0], CultureInfo.InvariantCulture));
        Require(process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) == values[1]
            && string.Equals(ActionWorkerProcessIdentity.Image(process),
                Path.Combine(root, "AgentAccess.Action.Worker.exe"), StringComparison.OrdinalIgnoreCase),
            "Owned action-worker process identity changed.");
        return process;
    }

    private static bool IsOwnedChildAlive(string root)
    {
        try { using var process = ReadOwnedChild(root); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static void DeleteOwnedPackage(DirectoryInfo root)
    {
        var full = Path.GetFullPath(root.FullName);
        Require(full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
            && root.Name.StartsWith("agentaccess-action-worker-", StringComparison.Ordinal)
            && (root.Attributes & FileAttributes.ReparsePoint) == 0,
            "Refusing cleanup outside the exact owned runtime directory.");
        foreach (var file in root.EnumerateFiles())
            Require((file.Attributes & FileAttributes.ReparsePoint) == 0, "Unexpected runtime link.");
        root.Delete(recursive: true);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
