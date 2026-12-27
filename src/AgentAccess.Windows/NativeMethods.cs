using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AgentAccess.Core;

namespace AgentAccess.Windows;

internal static class NativeMethods
{
    private delegate bool EnumWindowsProc(nint windowHandle, nint parameter);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint windowHandle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint windowHandle, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint windowHandle, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(nint windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

    public static nint GetBestTargetWindow()
    {
        var foreground = GetForegroundWindow();
        if (IsEligibleTargetWindow(foreground))
        {
            return foreground;
        }

        var first = ListTopLevelWindows().FirstOrDefault();
        return first is null ? nint.Zero : (nint)first.NativeWindowHandle;
    }

    public static bool IsValidWindowHandle(long nativeWindowHandle)
    {
        if (nativeWindowHandle == 0)
        {
            return false;
        }

        return IsWindow((nint)nativeWindowHandle);
    }

    public static IReadOnlyList<UiWindowCandidate> ListTopLevelWindows()
    {
        var windows = new List<UiWindowCandidate>();
        var currentProcessId = (uint)Environment.ProcessId;
        var zOrder = 0;

        _ = EnumWindows((windowHandle, _) =>
        {
            if (!IsWindowVisible(windowHandle))
            {
                return true;
            }

            GetWindowThreadProcessId(windowHandle, out var processId);
            if (processId == 0 || processId == currentProcessId)
            {
                return true;
            }

            var title = GetTitle(windowHandle);
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            windows.Add(new UiWindowCandidate(
                windowHandle.ToInt64(),
                unchecked((int)processId),
                TryGetProcessName(unchecked((int)processId)),
                title,
                zOrder++));
            return true;
        }, nint.Zero);

        return windows;
    }


    public static string? TryGetWindowTitle(long nativeWindowHandle)
    {
        if (!IsValidWindowHandle(nativeWindowHandle))
        {
            return null;
        }

        var title = GetTitle((nint)nativeWindowHandle);
        return string.IsNullOrWhiteSpace(title) ? null : title;
    }

    public static string? TryGetProcessName(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool IsEligibleTargetWindow(nint windowHandle)
    {
        if (windowHandle == nint.Zero || !IsWindow(windowHandle) || !IsWindowVisible(windowHandle))
        {
            return false;
        }

        _ = GetWindowThreadProcessId(windowHandle, out var processId);
        return processId != 0 && processId != (uint)Environment.ProcessId;
    }

    private static string GetTitle(nint windowHandle)
    {
        var length = GetWindowTextLength(windowHandle);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new StringBuilder(length + 1);
        return GetWindowText(windowHandle, buffer, buffer.Capacity) > 0
            ? buffer.ToString()
            : string.Empty;
    }
}
