using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AgentAccess.SampleTarget;

internal static class MatrixWindowFixture
{
    internal static bool TryStart(string[] args)
    {
        if (args.Length != 2 || args[0] != "--matrix-shared-fixture"
            || !Guid.TryParseExact(args[1], "N", out var identity)) return false;
        var signal = new EventWaitHandle(false, EventResetMode.ManualReset,
            "Local\\AgentAccess.Matrix.Fixture." + identity.ToString("N"));
        var owned = new MainWindow { ShowActivated = false };
        Application.Current.MainWindow = owned;
        owned.SourceInitialized += (_, _) =>
        {
            var token = new nint(Random.Shared.NextInt64(1, long.MaxValue));
            if (!SetProp(new WindowInteropHelper(owned).Handle, "AgentAccess.Matrix.OwnedFixture.1", token))
                throw new InvalidOperationException("MATRIX_FIXTURE_TOKEN_FAILED");
        };
        owned.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            if (!signal.WaitOne(0)) return;
            timer.Stop();
            signal.Dispose();
            new MainWindow { ShowActivated = false }.Show();
        };
        Application.Current.Exit += (_, _) => { timer.Stop(); signal.Dispose(); };
        timer.Start();
        return true;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProp(nint window, string name, nint value);
}
