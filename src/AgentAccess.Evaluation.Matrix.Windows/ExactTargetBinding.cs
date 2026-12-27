using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix.Windows;

// A source-only capability. No public constructor, JSON, or raw-identity ToString.
[JsonConverter(typeof(NonSerializableTargetConverter))]
internal sealed class ExactTargetBinding
{
    private readonly WindowLifetimeMonitor _lifetime;
    private readonly long _epoch;
    private readonly uint _thread;
    private readonly DateTime _start;
    private readonly SharedWindowCorrelation? _correlation;
    internal nint Handle { get; }
    internal int ProcessId { get; }
    internal string ProcessName { get; }
    internal MatrixApplicationTarget Target { get; }
    internal bool HasSharedCorrelation => _correlation is not null;

    internal ExactTargetBinding(nint handle, MatrixApplicationTarget target,
        WindowLifetimeMonitor lifetime, SharedWindowCorrelation? correlation = null)
    {
        Handle = handle;
        Target = target;
        _lifetime = lifetime;
        _thread = Native.GetWindowThreadProcessId(handle, out var processId);
        ProcessId = checked((int)processId);
        using var process = Process.GetProcessById(ProcessId);
        _start = process.StartTime.ToUniversalTime();
        ProcessName = process.ProcessName;
        _epoch = lifetime.Epoch(handle);
        _correlation = correlation;
        Validate();
    }

    internal bool IsCurrent
    {
        get
        {
            try { Validate(); return true; }
            catch (MatrixContractException) { return false; }
        }
    }

    internal void Validate()
    {
        try
        {
            using var process = Process.GetProcessById(ProcessId);
            var thread = Native.GetWindowThreadProcessId(Handle, out var processId);
            if (process.HasExited || process.StartTime.ToUniversalTime() != _start
                || !Native.IsWindowVisible(Handle) || thread != _thread || processId != ProcessId
                || _lifetime.Epoch(Handle) != _epoch
                || _correlation is not null && !_correlation.Matches(Handle, ProcessId))
                throw Failure();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            throw Failure();
        }
    }

    public override string ToString() => "Exact matrix target capability";
    private static MatrixContractException Failure() => new("MATRIX_TARGET_IDENTITY_INVALID",
        "The exact activated matrix target is no longer valid.");

    private static class Native
    {
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
        [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(nint window);
    }
}

internal sealed class NonSerializableTargetConverter : JsonConverter<ExactTargetBinding>
{
    public NonSerializableTargetConverter() { }
    public override ExactTargetBinding Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new JsonException("Matrix target capabilities cannot be deserialized.");
    public override void Write(Utf8JsonWriter writer, ExactTargetBinding value, JsonSerializerOptions options) =>
        throw new JsonException("Matrix target capabilities cannot be serialized.");
}

// Real shared-host recipes have no trusted activation acknowledgement/token today.
// They block before launch. Only the fixed SampleTarget fixture supplies a native token;
// the token belongs to the window itself and disappears on HWND destruction/reuse.
internal sealed class SharedWindowCorrelation
{
    internal const string FixtureProperty = "AgentAccess.Matrix.OwnedFixture.1";
    private readonly int _process;
    private readonly nint _token;
    private SharedWindowCorrelation(int process, nint token) { _process = process; _token = token; }
    internal static bool CanActivate(MatrixApplicationTarget target) => target switch
    {
        MatrixApplicationTarget.FileExplorer => false, // folder correlation cannot prove exclusive window/tab ownership
        MatrixApplicationTarget.WindowsSettings => false, // no per-activation correlation token
        MatrixApplicationTarget.Calculator => false, // no per-activation correlation token
        _ => true
    };
    internal static SharedWindowCorrelation ForSampleFixture(nint handle, int process)
    {
        using var owner = Process.GetProcessById(process);
        if (owner.ProcessName != "AgentAccess.SampleTarget") throw new InvalidOperationException("FIXTURE_OWNER_INVALID");
        var token = GetProp(handle, FixtureProperty);
        if (token == nint.Zero) throw new InvalidOperationException("FIXTURE_CORRELATION_MISSING");
        return new SharedWindowCorrelation(process, token);
    }
    internal bool Matches(nint handle, int process) => process == _process && GetProp(handle, FixtureProperty) == _token;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
}

// Started before activation. A destroy/create event changes the handle's epoch even
// when Windows later reuses the same HWND in the same process. No UI payload retained.
internal sealed class WindowLifetimeMonitor : IDisposable
{
    private const uint Fence = 0x8001;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<nint, long> _epochs = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<TaskCompletionSource> _fences = new();
    private uint _threadId;
    private int _failed;
    private int _disposed;
    private long _sequence;
    internal WindowLifetimeMonitor()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Matrix window lifetime" };
        _thread.Start();
        if (!_ready.Task.Wait(TimeSpan.FromSeconds(2))) { Dispose(); throw Failure(); }
        if (Volatile.Read(ref _failed) != 0) { Dispose(); throw Failure(); }
    }
    internal long Epoch(nint window)
    {
        if (Volatile.Read(ref _failed) != 0 || Volatile.Read(ref _disposed) != 0) throw Failure();
        var fence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fences.Enqueue(fence);
        if (!Native.PostThreadMessage(_threadId, Fence, 0, 0) || !fence.Task.Wait(TimeSpan.FromSeconds(2))) throw Failure();
        if (Volatile.Read(ref _failed) != 0 || Volatile.Read(ref _disposed) != 0) throw Failure();
        lock (_epochs) return _epochs.GetValueOrDefault(window);
    }
    private void Run()
    {
        _threadId = Native.GetCurrentThreadId();
        Native.WinEvent callback = (_, _, window, objectId, childId, _, _) =>
        {
            if (window == nint.Zero || objectId != 0 || childId != 0) return;
            lock (_epochs)
            {
                if (_epochs.Count >= 8192 && !_epochs.ContainsKey(window)) { Volatile.Write(ref _failed, 1); return; }
                _epochs[window] = ++_sequence;
            }
        };
        _ = Native.PeekMessage(out _, 0, 0, 0, 0);
        var hook = Native.SetWinEventHook(0x8000, 0x8001, 0, callback, 0, 0, 0);
        if (hook == nint.Zero) Volatile.Write(ref _failed, 1);
        _ready.TrySetResult();
        try
        {
            while (Native.GetMessage(out var message, 0, 0, 0) > 0)
            {
                if (message.Message == Fence)
                    while (_fences.TryDequeue(out var pending)) pending.TrySetResult();
                else { Native.TranslateMessage(ref message); Native.DispatchMessage(ref message); }
            }
        }
        finally
        {
            if (hook != nint.Zero) Native.UnhookWinEvent(hook);
            GC.KeepAlive(callback);
            Volatile.Write(ref _failed, 1);
        }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_threadId != 0) Native.PostThreadMessage(_threadId, 0x0012, 0, 0);
        if (!_thread.Join(TimeSpan.FromSeconds(2))) Volatile.Write(ref _failed, 1);
    }
    private static MatrixContractException Failure() => new("MATRIX_WINDOW_LIFETIME_UNAVAILABLE",
        "Exact matrix window lifetime could not be verified.");
    private static class Native
    {
        internal delegate void WinEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);
        [StructLayout(LayoutKind.Sequential)]
        internal struct MessageData
        { internal nint Window; internal uint Message; internal nuint WParam; internal nint LParam; internal uint Time; internal int X; internal int Y; internal uint Private; }
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] internal static extern nint SetWinEventHook(uint min, uint max, nint module, WinEvent callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool UnhookWinEvent(nint hook);
        [DllImport("user32.dll")] internal static extern int GetMessage(out MessageData message, nint window, uint min, uint max);
        [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PeekMessage(out MessageData message, nint window, uint min, uint max, uint flags);
        [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool TranslateMessage(ref MessageData message);
        [DllImport("user32.dll")] internal static extern nint DispatchMessage(ref MessageData message);
        [DllImport("user32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);
    }
}
