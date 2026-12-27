using System.Diagnostics;
using System.Globalization;
using System.IO;
using AgentAccess.Core;
using AgentAccess.Provider.Supervisor;

internal static partial class BackgroundActionAcceptance
{
    private static string SampleExecutable() => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../AgentAccess.SampleTarget/bin/Release/net10.0-windows/AgentAccess.SampleTarget.exe"));

    private static string RealWorkerExecutable() => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../AgentAccess.Provider.Worker/bin/Release/net10.0-windows/AgentAccess.Provider.Worker.exe"));

    private static async Task ReplacedIdentityAsync(string faultWorker)
    {
        var original = await GetFixtureAsync();
        await using var supervisor = new ProviderSupervisor(NativeOptions(RealWorkerExecutable()));
        var snapshot = await supervisor.CaptureWindowAsync(original.Handle);
        var captured = Find(snapshot, "ProjectName");
        var root = snapshot.Elements.Single(element => element.ParentId is null);
        var oldProcess = original.Target.Id;
        var oldStart = original.Target.StartTime.ToUniversalTime().Ticks;
        var oldRequest = new UiActionRequest(snapshot.Id, captured.Id, UiActionKind.SetValue,
            "must-not-reach-replacement", Confirmed: true);
        _fixture = null;
        await StopSampleAsync(original.Target);
        Process? replacement = null;
        try
        {
            replacement = StartSample(SampleExecutable(), witness: false, "--replacement-target");
            await WaitForWindowAsync(replacement);
            Require(replacement.StartTime.ToUniversalTime().Ticks != oldStart,
                "Replacement did not establish a new process-start identity.");
            var current = new Fixture(replacement, original.Witness);
            _fixture = current;
            replacement = null; // The shared fixture now owns exact cleanup.
            // Fixture teardown/relaunch is orchestration, not the product action
            // under test. Re-establish a stable unrelated witness after the
            // replacement exists, then measure only stale-action rejection and
            // verification for foreground/pointer preservation.
            await current.RequireStableWitnessAsync();
            var before = current.Before();
            var rejected = await supervisor.ExecuteAsync(oldRequest);
            Require(!rejected.Succeeded
                && rejected.ErrorCode is "TARGET_NOT_FOUND" or "TARGET_IDENTITY_CHANGED",
                "Destroyed HWND authority reached a replacement process.");
            Require(supervisor.CurrentSnapshotId is null, "Destroyed target retained action registry.");
            var read = await supervisor.CaptureObservationWindowAsync(current.Handle);
            Require(Find(read, "ProjectName").Value == "Sample Project",
                "A stale action mutated the replacement target.");
            current.Verify(before, "DestroyedHwndAndReplacementRejected");

            await ProbeAsync(faultWorker, "nativepriorprocess", "TARGET_IDENTITY_CHANGED",
                oldProcess.ToString(CultureInfo.InvariantCulture));
            await ProbeAsync(faultWorker, "nativepriorstart", "TARGET_IDENTITY_CHANGED",
                oldStart.ToString(CultureInfo.InvariantCulture));
            await ProbeAsync(faultWorker, "nativepriorruntime", "ELEMENT_NOT_FOUND",
                string.Join(",", captured.RuntimeId));
            await ProbeAsync(faultWorker, "nativepriorroot", "TARGET_IDENTITY_CHANGED",
                string.Join(",", root.RuntimeId));
        }
        finally
        {
            await StopSampleAsync(replacement);
            if (_fixture is null) await StopSampleAsync(original.Witness);
        }
    }

    internal static async Task AncestryAsync(string faultWorker)
    {
        var fixture = await GetFixtureAsync();
        await ProbeAsync(faultWorker, "nativeancestry", null,
            fixture.Witness.MainWindowHandle.ToInt64().ToString(CultureInfo.InvariantCulture));
        var before = fixture.Before();
        var deep = StartSample(SampleExecutable(), witness: false, "--deep-ancestry-target");
        try
        {
            await WaitForWindowAsync(deep);
            var deepFixture = new Fixture(deep, fixture.Witness);
            await ProbeAsync(faultWorker, "nativedepth", null, fixtureOverride: deepFixture);
            fixture.Verify(before, "MaximumAncestorDepthExhaustion");
        }
        finally
        {
            await StopSampleAsync(deep);
        }
    }

    private static async Task VerifyUnknownMutationAsync(Fixture fixture, UiSnapshot before)
    {
        await using var read = new ProviderSupervisor(NativeOptions(RealWorkerExecutable()));
        var observed = await read.CaptureObservationWindowAsync(fixture.Handle);
        Require(read.CurrentSnapshotId is null, "Read-only unknown-outcome probe published authority.");
        Require(Find(observed, "Progress").State.RangeValue
                == Find(before, "Progress").State.RangeValue + 25,
            "The unknown-outcome fixture did not dispatch exactly one native Invoke.");
        Console.WriteLine("PASS native unknown outcome: one Invoke dispatched; fresh read verified; authority revoked");
    }
}
