using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Provider.Supervisor;
using AgentAccess.Windows;

internal static partial class BackgroundActionAcceptance
{
    private static Fixture? _fixture;
    private static int _verifiedFamilies;

    private static async Task<Fixture> GetFixtureAsync()
    {
        if (_fixture is not null) return _fixture;
        var samplePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../AgentAccess.SampleTarget/bin/Release/net10.0-windows/AgentAccess.SampleTarget.exe"));
        var target = StartSample(samplePath, witness: false);
        Process? witness = null;
        try
        {
            await WaitForWindowAsync(target);
            witness = StartSample(samplePath, witness: true);
            await WaitForWindowAsync(witness);
            // Explicit Focus stages only the fixed witness before measurement.
            // It is never used after a mutation or to repair a failed observation.
            var stageWorker = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../AgentAccess.Provider.Worker/bin/Release/net10.0-windows/AgentAccess.Provider.Worker.exe"));
            await using (var stage = new ProviderSupervisor(NativeOptions(stageWorker)))
            {
                UiSnapshot? capture = null;
                UiElement? anchor = null;
                for (var attempt = 0; attempt < 60 && anchor is null; attempt++)
                {
                    capture = await stage.CaptureWindowAsync(witness.MainWindowHandle.ToInt64());
                    Require(capture.Window.ProcessId == witness.Id, "Witness capture identity mismatch.");
                    anchor = capture.Elements.SingleOrDefault(element => element.AutomationId == "ForegroundWitnessAnchor");
                    if (anchor is null) await Task.Delay(50);
                }
                Require(anchor is not null,
                    $"Witness native anchor unavailable; elements={capture!.Elements.Count}; roles={string.Join(",", capture.Elements.Select(element => element.Role).Distinct().Order(StringComparer.Ordinal))}.");
                var focused = await stage.ExecuteAsync(new UiActionRequest(
                    capture!.Id, anchor!.Id, UiActionKind.Focus, Confirmed: true));
                Require(focused.Succeeded, "Explicit witness staging Focus failed.");
            }
            var fixture = new Fixture(target, witness);
            await fixture.RequireStableWitnessAsync();
            _fixture = fixture;
            return fixture;
        }
        catch
        {
            await StopSampleAsync(witness);
            await StopSampleAsync(target);
            throw;
        }
    }

    internal static async Task DisposeAsync()
    {
        if (_fixture is not { } fixture) return;
        _fixture = null;
        await StopSampleAsync(fixture.Witness);
        await StopSampleAsync(fixture.Target);
    }

    private static Process StartSample(string path, bool witness, string? fixtureMode = null)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (witness) info.ArgumentList.Add("--foreground-witness");
        else if (fixtureMode is "--replacement-target" or "--deep-ancestry-target")
            info.ArgumentList.Add(fixtureMode);
        else if (fixtureMode is not null) throw new InvalidOperationException("Unknown synthetic fixture.");
        return Process.Start(info)
            ?? throw new InvalidOperationException("Synthetic fixture launch failed.");
    }

    private static async Task WaitForWindowAsync(Process process)
    {
        for (var index = 0; index < 200; index++)
        {
            process.Refresh();
            if (process.HasExited) throw new InvalidOperationException("Synthetic fixture exited.");
            if (process.MainWindowHandle != IntPtr.Zero) return;
            await Task.Delay(25);
        }
        throw new InvalidOperationException("Synthetic fixture window unavailable.");
    }

    private static async Task StopSampleAsync(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                _ = process.CloseMainWindow();
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (TimeoutException)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
        finally { process.Dispose(); }
    }

    private static ProviderSupervisorOptions NativeOptions(string path) => new(
        path,
        StartupTimeout: TimeSpan.FromSeconds(5),
        RequestTimeout: TimeSpan.FromSeconds(6),
        HeartbeatInterval: TimeSpan.FromMilliseconds(250),
        HeartbeatTimeout: TimeSpan.FromSeconds(8),
        MaximumFrameBytes: ProviderProtocolConstants.DefaultMaxFrameBytes,
        MaximumRestarts: 3,
        RestartWindow: TimeSpan.FromMinutes(1),
        MinimumRestartBackoff: TimeSpan.Zero,
        MaximumRestartBackoff: TimeSpan.Zero);

    private static UiElement Find(UiSnapshot snapshot, string automationId) =>
        snapshot.Elements.Single(element => element.AutomationId == automationId);

    private static void Require(bool condition, string code)
    {
        if (!condition) throw new InvalidOperationException(code);
    }

    private sealed record Fixture(Process Target, Process Witness)
    {
        internal long Handle => Target.MainWindowHandle.ToInt64();

        internal async Task RequireStableWitnessAsync()
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (DesktopSafetyObservation.ReadForeground() == Witness.MainWindowHandle)
                {
                    var before = DesktopSafetyObservation.Capture();
                    await Task.Delay(300);
                    if (before == DesktopSafetyObservation.Capture()) return;
                }
                await Task.Delay(25);
            }
            var foreground = DesktopSafetyObservation.ReadForeground();
            throw new InvalidOperationException(
                $"Unrelated synthetic foreground witness did not settle; foregroundAvailable={foreground != IntPtr.Zero}; witnessForeground={foreground == Witness.MainWindowHandle}.");
        }

        internal DesktopSafetyObservation Before()
        {
            var result = DesktopSafetyObservation.Capture();
            Require(result.Foreground == Witness.MainWindowHandle,
                "Unrelated witness foreground precondition failed.");
            return result;
        }

        internal void Verify(DesktopSafetyObservation before, string family)
        {
            var after = DesktopSafetyObservation.Capture();
            Require(before.Foreground == after.Foreground
                && after.Foreground == Witness.MainWindowHandle,
                "Foreground preservation failed.");
            Require(before.PointerX == after.PointerX && before.PointerY == after.PointerY,
                "Pointer preservation failed.");
            Console.WriteLine($"PASS native {family}: semantic=True foregroundEqual=True pointerEqual=True");
        }
    }

    private static async Task ProbeCoreAsync(string faultWorker, string mode, string? expectedCode,
        string? probeValue, Fixture? fixtureOverride)
    {
        var fixture = fixtureOverride ?? await GetFixtureAsync();
        var before = fixture.Before();
        Environment.SetEnvironmentVariable("AGENTACCESS_PROVIDER_FAULT_MODE", mode);
        await using var supervisor = new ProviderSupervisor(NativeOptions(faultWorker));
        try
        {
            var snapshot = await supervisor.CaptureWindowAsync(fixture.Handle);
            Environment.SetEnvironmentVariable("AGENTACCESS_PROVIDER_FAULT_MODE", null);
            var element = mode == "nativedepth"
                ? snapshot.Elements.Single(element => element.ParentId is null)
                : Find(snapshot, mode == "nativeunknown" ? "RunAction" : "ProjectName");
            var request = new UiActionRequest(snapshot.Id, element.Id,
                mode == "nativeunknown" ? UiActionKind.Invoke : UiActionKind.SetValue,
                mode == "nativeunknown" ? null : probeValue ?? "synthetic-background-proof", Confirmed: true);
            var workerIdentity = supervisor.Health.WorkerProcessId;
            var result = await supervisor.ExecuteAsync(request);
            Require(result.ErrorCode == expectedCode, $"Native probe outcome mismatch: {mode}.");
            Require(result.Succeeded == (expectedCode is null), "Native probe success mismatch.");
            Require(supervisor.CurrentSnapshotId is null, "Attempt retained registry authority.");
            Require(!JsonSerializer.Serialize(result).Contains("SYNTHETIC_PRIVATE", StringComparison.Ordinal),
                "Native provider diagnostics escaped.");
            if (expectedCode is "FOREGROUND_CHANGED" or "ACTION_OUTCOME_UNKNOWN")
            {
                Require(supervisor.Health.State == ProviderSupervisorState.Faulted,
                    "Safety failure did not fault supervisor.");
                Require(supervisor.Health.RestartCount == 0, "Safety failure restarted authority.");
                Require(workerIdentity is > 0 && supervisor.Health.WorkerProcessId is null,
                    "Faulted generation retained a worker identity.");
                var exited = false;
                try
                {
                    using var failedWorker = Process.GetProcessById(workerIdentity!.Value);
                    exited = failedWorker.HasExited;
                }
                catch (ArgumentException) { exited = true; }
                Require(exited, "Safety failure did not physically terminate its worker.");
                var stale = await supervisor.ExecuteAsync(request);
                Require(stale.ErrorCode == "PROVIDER_ACTION_AUTHORITY_REVOKED",
                    "Faulted authority accepted later mutation.");
                var rejected = false;
                try { _ = await supervisor.CaptureWindowAsync(fixture.Handle); }
                catch (ProviderProtocolException ex)
                    when (ex.ErrorCode == "PROVIDER_ACTION_AUTHORITY_REVOKED")
                { rejected = true; }
                Require(rejected, "Ordinary recapture recovered faulted authority.");
            }
            if (mode == "nativeunknown") await VerifyUnknownMutationAsync(fixture, snapshot);
            if (mode == "nativeforeground")
            {
                await using var reader = new ProviderSupervisor(NativeOptions(RealWorkerExecutable()));
                var observed = await reader.CaptureObservationWindowAsync(fixture.Handle);
                Require(Find(observed, "ProjectName").Value == Find(snapshot, "ProjectName").Value,
                    "Pre-dispatch foreground failure mutated the target.");
                Console.WriteLine("PASS native foreground fault: client rejected before dispatch; worker terminated; stale authority rejected");
            }
            fixture.Verify(before, mode);
        }
        finally { Environment.SetEnvironmentVariable("AGENTACCESS_PROVIDER_FAULT_MODE", null); }
    }

    internal static async Task IdentitiesAsync(string faultWorker)
    {
        foreach (var (mode, code) in new[]
        {
            ("nativewronghwnd", "TARGET_NOT_FOUND"),
            ("nativewrongprocess", "TARGET_IDENTITY_CHANGED"),
            ("nativewrongstart", "TARGET_IDENTITY_CHANGED"),
            ("nativewrongruntime", "ELEMENT_NOT_FOUND"),
            ("nativewrongroot", "TARGET_IDENTITY_CHANGED"),
            ("nativeunstable", "UNSTABLE_ELEMENT_ID")
        })
        {
            await ProbeAsync(faultWorker, mode, code);
        }
        await ReplacedIdentityAsync(faultWorker);
    }

    internal static Task ProbeAsync(string faultWorker, string mode, string? expectedCode,
        string? probeValue = null) => ProbeCoreAsync(faultWorker, mode, expectedCode, probeValue, null);

    private static Task ProbeAsync(string faultWorker, string mode, string? expectedCode,
        Fixture fixtureOverride) => ProbeCoreAsync(faultWorker, mode, expectedCode, null, fixtureOverride);

    internal static Task PointerAsync()
    {
        Require(_verifiedFamilies >= 10, "Not every native mutation family established pointer evidence.");
        return Task.CompletedTask;
    }
}
