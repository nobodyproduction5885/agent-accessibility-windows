using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using AgentAccess.Core;

namespace AgentAccess.Overlay;

internal partial class HighlightWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private nint _handle;
    private bool _closed;

    public HighlightWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            var styles = GetWindowLongPtr(_handle, GwlExStyle).ToInt64();
            _ = SetWindowLongPtr(
                _handle,
                GwlExStyle,
                new nint(styles
                    | WsExTransparent
                    | WsExToolWindow
                    | WsExNoActivate));
        };
        Closed += (_, _) => _closed = true;
    }

    internal nint NativeHandleForTest => _handle;
    internal long ExtendedStyleForTest =>
        _handle == 0 ? 0 : GetWindowLongPtr(_handle, GwlExStyle).ToInt64();
    internal bool IsClosedForTest => _closed;

    internal (int Left, int Top, int Width, int Height) NativeBoundsForTest
    {
        get
        {
            if (_handle == 0 || !GetWindowRect(_handle, out var rectangle))
            {
                return default;
            }

            return (
                rectangle.Left,
                rectangle.Top,
                rectangle.Right - rectangle.Left,
                rectangle.Bottom - rectangle.Top);
        }
    }

    public bool ShowElement(
        UiSnapshot snapshot,
        UiElement element,
        ProviderSnapshotMetadata? metadata,
        ProviderHealthSnapshot? health)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(element);
        var retainedElement = snapshot.Find(element.Id);
        if (retainedElement is null
            || metadata is null
            || health is null
            || !string.Equals(
                metadata.SnapshotId,
                snapshot.Id,
                StringComparison.Ordinal)
            || health.State != ProviderSupervisorState.Ready
            || metadata.Generation != health.Generation
            || retainedElement.Bounds.IsEmpty
            || retainedElement.State.Offscreen
            || snapshot.Window.NativeWindowHandle <= 0
            || !IsWindow((nint)snapshot.Window.NativeWindowHandle))
        {
            Hide();
            return false;
        }

        _ = GetWindowThreadProcessId(
            (nint)snapshot.Window.NativeWindowHandle,
            out var processId);
        if (processId != snapshot.Window.ProcessId
            || retainedElement.ProcessId != snapshot.Window.ProcessId
            || retainedElement.NativeWindowHandle
                != snapshot.Window.NativeWindowHandle)
        {
            Hide();
            return false;
        }

        if (!IsVisible)
        {
            Show();
        }

        var left = checked((int)Math.Floor(retainedElement.Bounds.X - 3));
        var top = checked((int)Math.Floor(retainedElement.Bounds.Y - 3));
        var width = Math.Max(
            6,
            checked((int)Math.Ceiling(retainedElement.Bounds.Width + 6)));
        var height = Math.Max(
            6,
            checked((int)Math.Ceiling(retainedElement.Bounds.Height + 6)));
        if (SetWindowPos(
            _handle,
            new nint(-1),
            left,
            top,
            width,
            height,
            SwpNoActivate | SwpShowWindow))
        {
            return true;
        }

        Hide();
        return false;
    }

    public void Clear()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint windowHandle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint windowHandle,
        out int processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(
        nint windowHandle,
        out NativeRectangle rectangle);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(
        nint windowHandle,
        int index,
        nint newLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint windowHandle,
        nint insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
