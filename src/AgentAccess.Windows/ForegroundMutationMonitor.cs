using System.Runtime.InteropServices;

namespace AgentAccess.Windows;

// These read-only User32 calls are thread-safe and independent of UIA. The
// dedicated sampler latches changes while the serialized UIA thread is blocked
// inside a provider call. No hooks, input, activation, or restoration is used.
internal sealed class ForegroundMutationMonitor : IDisposable
{
    private readonly Func<IntPtr> _read;
    private readonly IntPtr _expected;
    private readonly Thread _sampler;
    private int _changed;
    private int _stopped;

    internal ForegroundMutationMonitor(Func<IntPtr> read, IntPtr? expected = null)
    {
        _read = read;
        _expected = expected ?? read();
        if (_expected == IntPtr.Zero)
        {
            throw new ForegroundSafetyException();
        }
        _sampler = new Thread(Sample)
        {
            IsBackground = true,
            Name = "AgentAccess foreground safety observer"
        };
        _sampler.Start();
    }

    internal void EnsureUnchanged()
    {
        Observe();
        if (Volatile.Read(ref _changed) != 0)
        {
            throw new ForegroundSafetyException();
        }
    }

    private void Observe()
    {
        try
        {
            if (_read() != _expected)
            {
                Interlocked.Exchange(ref _changed, 1);
            }
        }
        catch
        {
            Interlocked.Exchange(ref _changed, 1);
        }
    }

    private void Sample()
    {
        while (Volatile.Read(ref _stopped) == 0)
        {
            Observe();
            Thread.Sleep(1);
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _stopped, 1);
        _sampler.Join();
    }
}

internal sealed class ForegroundSafetyException : Exception
{
    internal ForegroundSafetyException()
        : base("The foreground window changed during the semantic action.")
    {
    }
}

internal readonly record struct DesktopSafetyObservation(
    IntPtr Foreground, int PointerX, int PointerY)
{
    internal static IntPtr ReadForeground() => GetForegroundWindow();

    internal static DesktopSafetyObservation Capture()
    {
        if (!GetCursorPos(out var point))
        {
            throw new InvalidOperationException("Pointer observation is unavailable.");
        }
        return new DesktopSafetyObservation(ReadForeground(), point.X, point.Y);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        internal int X;
        internal int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);
}
