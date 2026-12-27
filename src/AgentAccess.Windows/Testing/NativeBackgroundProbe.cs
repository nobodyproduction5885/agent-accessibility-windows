using System.Runtime.InteropServices;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using UIA = Interop.UIAutomationClient;

namespace AgentAccess.Windows;

// Compiled only into the disposable FaultTarget worker, never AgentAccess.Windows
// or a product role. All native calls remain on UiaOperationExecutor.
internal static class NativeBackgroundProbe
{
    private static readonly UiaElementRegistry Registry = new();
    private static readonly UiaOperationExecutor Executor = new();
    private static readonly UiaSnapshotSource Source = new(Registry, Executor);
    private const string Token = "synthetic-native-registry";

    internal static object Handle(ProviderEnvelope envelope, long generation, string mode)
    {
        if (envelope.Operation == ProviderOperation.ListWindows)
            return new ProviderListWindowsResponse(Source.ListWindowsAsync().GetAwaiter().GetResult()
                .Where(window => window.ProcessName == "AgentAccess.SampleTarget"
                    && window.Title == "AgentAccess Sample Target").ToArray());

        if (envelope.Operation is ProviderOperation.CaptureWindow
            or ProviderOperation.CaptureObservationWindow)
        {
            var request = ProviderJson.ReadPayload<ProviderCaptureRequest>(envelope);
            var snapshot = mode == "nativepure"
                ? Executor.ExecuteAsync(() => CaptureNative(request)).GetAwaiter().GetResult()
                : envelope.Operation == ProviderOperation.CaptureWindow
                ? Source.CaptureWindowAsync(request.NativeWindowHandle!.Value).GetAwaiter().GetResult()
                : Source.CaptureObservationWindowAsync(request.NativeWindowHandle!.Value).GetAwaiter().GetResult();
            if (snapshot.Window.ProcessName != "AgentAccess.SampleTarget")
            {
                throw new InvalidOperationException("Synthetic target identity required.");
            }
            return new ProviderCaptureResponse(snapshot, generation,
                request.PublishActionRegistry ? Token : null,
                new ProviderCaptureDiagnostics(0, snapshot.Elements.Count, snapshot.Truncated));
        }

        var action = ProviderJson.ReadPayload<ProviderExecuteActionRequest>(envelope);
        UiActionResult result;
        try
        {
            if (action.Generation != generation || action.RegistryToken != Token)
            {
                throw new InvalidOperationException("Synthetic registry authority rejected.");
            }
            result = Executor.ExecuteAsync(() => Run(action.Action, mode)).GetAwaiter().GetResult();
        }
        finally
        {
            Registry.Invalidate();
        }
        return new ProviderExecuteActionResponse(result, true, generation);
    }

    private static UiSnapshot CaptureNative(ProviderCaptureRequest request)
    {
        UIA.IUIAutomation automation = new UIA.CUIAutomation8();
        ((UIA.IUIAutomation2)automation).AutoSetFocus = 0;
        var handle = request.NativeWindowHandle!.Value;
        var root = automation.ElementFromHandle(new IntPtr(handle));
        var element = root.FindFirst((UIA.TreeScope)4,
            automation.CreatePropertyCondition(30011, "ProjectName"));
        using var process = System.Diagnostics.Process.GetProcessById(root.CurrentProcessId);
        if (process.ProcessName != "AgentAccess.SampleTarget")
            throw new InvalidOperationException("Synthetic process required.");
        var rootModel = NativeModel(root, "native-root", null, new[] { "native-value" }, 0, handle);
        var valueModel = NativeModel(element, "native-value", "native-root", Array.Empty<string>(), 1, handle);
        var snapshot = new UiSnapshot(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow,
            new UiWindow(rootModel.Id, "Synthetic native target", process.Id, process.ProcessName, handle),
            null, new[] { rootModel, valueModel }, false, request.MaxDepth, request.MaxElements);
        Registry.Replace(snapshot, BackgroundSafeUiaActionClient.ReadProcessStartTime(process.Id),
            new Dictionary<string, NativeCaptureElement>
            {
                [rootModel.Id] = new NativeCaptureElement(automation, root),
                [valueModel.Id] = new NativeCaptureElement(automation, element)
            });
        return snapshot;
    }

    private static UiElement NativeModel(UIA.IUIAutomationElement element, string id,
        string? parent, IReadOnlyList<string> children, int depth, long handle) =>
        new(id, parent, parent is null ? "window" : "textbox", string.Empty, null,
            parent is null ? "NativeRoot" : "ProjectName", string.Empty, "WPF", string.Empty,
            new UiBounds(0, 0, 100, 100),
            new UiElementState(true, false, false, false, false, false),
            Array.Empty<string>(), new[] { UiActionKind.SetValue }, children, depth,
            element.CurrentProcessId, handle, element.GetRuntimeId(), id);

    private static UiActionResult Run(UiActionRequest request, string mode)
    {
        if (Registry.TryGet(request.SnapshotId, request.ElementId, out var registered)
            != UiaElementLookupStatus.Found || registered is null)
        {
            return UiaActionBroker.Fail(request, "STALE_SNAPSHOT", "Synthetic stale authority.");
        }
        if (mode == "nativerawfailure")
        {
            const string privateSentinel = "SYNTHETIC_PRIVATE_UI_VALUE_PATH_TITLE_SECRET";
            Console.Out.WriteLine(privateSentinel);
            Console.Error.WriteLine(privateSentinel);
            return UiaActionBroker.Fail(request, privateSentinel, privateSentinel);
        }
        if (mode == "nativedepth")
        {
            UIA.IUIAutomation automation = new UIA.CUIAutomation8();
            ((UIA.IUIAutomation2)automation).AutoSetFocus = 0;
            var root = automation.ElementFromHandle(new IntPtr(registered.NativeWindowHandle));
            var leaf = root.FindFirst((UIA.TreeScope)4,
                automation.CreatePropertyCondition(30011, "DepthBoundaryLeaf"));
            var current = leaf;
            var depth = 0;
            while (current is not null && depth < 64
                && !current.GetRuntimeId().SequenceEqual(registered.RootRuntimeId))
            {
                current = automation.ControlViewWalker.GetParentElement(current);
                depth++;
            }
            if (current is null || depth < 32 || depth >= 64
                || BackgroundSafeUiaActionClient.MaxAncestorDepth != 32)
                throw new InvalidOperationException("Native depth fixture did not cross the fixed bound.");
            try
            {
                _ = BackgroundSafeUiaActionClient.CollectApprovedAncestors(
                    automation, leaf, registered.RootRuntimeId, registered.ProcessId);
            }
            catch (BackgroundSafeUiaActionClient.BackgroundActionException ex)
                when (ex.Code == "SCROLL_ANCESTOR_BOUNDARY_UNRESOLVED")
            {
                return UiaActionBroker.Success(request, "Native ancestry exhausted the fixed 32-element bound.");
            }
            throw new InvalidOperationException("Exhausted native ancestry was accepted.");
        }
        if (mode == "nativeautofocus")
        {
            UIA.IUIAutomation automation = new UIA.CUIAutomation8();
            var client = (UIA.IUIAutomation2)automation;
            client.AutoSetFocus = 1;
            var rejected = false;
            try { BackgroundSafeUiaActionClient.RequireAutomaticFocusDisabled(client); }
            catch { rejected = true; }
            if (!rejected) throw new InvalidOperationException("Enabled automatic focus was accepted.");
            client.AutoSetFocus = 0;
            BackgroundSafeUiaActionClient.RequireAutomaticFocusDisabled(client);
            return UiaActionBroker.Success(request, "Native automatic-focus readback verified.");
        }
        if (mode == "nativeforeground")
        {
            // Exercise a transient change and return to the original synthetic
            // reading while the UIA execution thread is occupied.
            long reading = 1;
            using var monitor = new ForegroundMutationMonitor(
                () => new IntPtr(Interlocked.Read(ref reading)));
            Interlocked.Exchange(ref reading, 2);
            Thread.Sleep(40);
            Interlocked.Exchange(ref reading, 1);
            var transientRejected = false;
            try { monitor.EnsureUnchanged(); }
            catch (ForegroundSafetyException) { transientRejected = true; }
            if (!transientRejected)
                throw new InvalidOperationException("Transient foreground change was lost.");
            // Inject the read failure through the actual native action client as
            // well. The synthetic reader changes before dispatch; no desktop
            // focus or input is modified by this fault fixture.
            var reads = 0;
            var faultingClient = new BackgroundSafeUiaActionClient(foregroundReader: () =>
                new IntPtr(Interlocked.Increment(ref reads) == 1 ? 1 : 2));
            return faultingClient.Execute(request, registered.ToActionBinding());
        }

        registered = mode switch
        {
            "nativepriorprocess" => registered with { ProcessId = checked((int)ReadPositiveNumber(request.Value)) },
            "nativepriorstart" => registered with { ProcessStartTimeUtcTicks = ReadPositiveNumber(request.Value) },
            "nativepriorruntime" => registered with { RuntimeId = ReadRuntimeId(request.Value) },
            "nativepriorroot" => registered with { RootRuntimeId = ReadRuntimeId(request.Value) },
            "nativewronghwnd" => registered with { NativeWindowHandle = 1 },
            "nativewrongprocess" => registered with { ProcessId = Environment.ProcessId },
            "nativewrongstart" => registered with { ProcessStartTimeUtcTicks = 1 },
            "nativewrongruntime" => registered with { RuntimeId = new[] { int.MaxValue } },
            "nativewrongroot" => registered with { RootRuntimeId = new[] { int.MaxValue } },
            "nativeunstable" => registered with { RuntimeId = Array.Empty<int>() },
            _ => registered
        };
        if (mode == "nativeancestry")
        {
            UIA.IUIAutomation automation = new UIA.CUIAutomation8();
            var root = automation.ElementFromHandle(new IntPtr(registered.NativeWindowHandle));
            var foreign = automation.ElementFromHandle(new IntPtr(ReadPositiveNumber(request.Value)));
            using var foreignProcess = System.Diagnostics.Process.GetProcessById(foreign.CurrentProcessId);
            if (foreignProcess.ProcessName != "AgentAccess.SampleTarget"
                || foreign.CurrentProcessId == registered.ProcessId)
                throw new InvalidOperationException("A distinct synthetic witness process is required.");
            _ = BackgroundSafeUiaActionClient.CollectApprovedAncestors(
                automation, root, registered.RootRuntimeId, registered.ProcessId);
            var rejected = false;
            try
            {
                _ = BackgroundSafeUiaActionClient.CollectApprovedAncestors(
                    automation, root, foreign.GetRuntimeId(), registered.ProcessId);
            }
            catch { rejected = true; }
            if (!rejected) throw new InvalidOperationException("Cross-root ancestry was accepted.");
            rejected = false;
            try
            {
                _ = BackgroundSafeUiaActionClient.CollectApprovedAncestors(
                    automation, root, registered.RootRuntimeId, foreign.CurrentProcessId);
            }
            catch { rejected = true; }
            if (!rejected) throw new InvalidOperationException("Cross-process ancestry was accepted.");
            return UiaActionBroker.Success(request, "Approved root and process ancestry verified.");
        }
        var clientForAction = mode == "nativeunknown"
            ? new BackgroundSafeUiaActionClient(afterDispatch: () =>
                throw new COMException("SYNTHETIC_PRIVATE_UI_VALUE_PATH_TITLE_SECRET"))
            : new BackgroundSafeUiaActionClient();
        return clientForAction.Execute(request, registered.ToActionBinding());
    }

    private static long ReadPositiveNumber(string? value) =>
        value is { Length: > 0 and <= 24 }
        && long.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0
            ? number : throw new InvalidOperationException("Bounded synthetic identity required.");

    private static int[] ReadRuntimeId(string? value)
    {
        if (value is not { Length: > 0 and <= 512 })
            throw new InvalidOperationException("Bounded synthetic runtime identity required.");
        var parts = value.Split(',');
        if (parts.Length is < 1 or > 32)
            throw new InvalidOperationException("Bounded synthetic runtime identity required.");
        return parts.Select(part => int.TryParse(part, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number : throw new InvalidOperationException("Synthetic runtime identity is invalid.")).ToArray();
    }
}
