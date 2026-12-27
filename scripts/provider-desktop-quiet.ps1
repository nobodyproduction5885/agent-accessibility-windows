[CmdletBinding()]
param(
    [ValidateRange(1, 120)] [int] $QuietSeconds = 30,
    [ValidateRange(30, 3600)] [int] $MaxWaitSeconds = 600
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'NOT_RUN: quiet-desktop preflight requires Windows.' }
if ($QuietSeconds -gt $MaxWaitSeconds) { throw 'Quiet duration exceeds wait limit.' }

# Passive observation only. No input hooks, focus changes, or mutation.
if (-not ('AgentAccessQuietReadOnlyV1' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

public static class AgentAccessQuietReadOnlyV1
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Tick; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point value);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo value);

    private static bool TryRead(out int x, out int y, out long foreground, out uint input)
    {
        x = y = 0; foreground = 0; input = 0;
        if (!GetCursorPos(out var point)) return false;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero) return false;
        var last = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref last)) return false;
        x = point.X; y = point.Y; foreground = window.ToInt64(); input = last.Tick;
        return true;
    }

    public static bool Wait(int quietSeconds, int maxWaitSeconds,
        out int transitions, out int unavailable)
    {
        transitions = 0; unavailable = 0;
        var stopwatch = Stopwatch.StartNew();
        var quietSince = Stopwatch.GetTimestamp();
        bool baselineValid = false;
        int lastX = 0, lastY = 0;
        long lastWindow = 0;
        uint lastInput = 0;
        while (stopwatch.Elapsed.TotalSeconds < maxWaitSeconds)
        {
            if (!TryRead(out var x, out var y, out var window, out var input))
            {
                unavailable++;
                baselineValid = false;
                quietSince = Stopwatch.GetTimestamp();
            }
            else if (!baselineValid)
            {
                baselineValid = true;
                lastX = x; lastY = y; lastWindow = window; lastInput = input;
                quietSince = Stopwatch.GetTimestamp();
            }
            else if (lastX != x || lastY != y || lastWindow != window || lastInput != input)
            {
                transitions++;
                lastX = x; lastY = y; lastWindow = window; lastInput = input;
                quietSince = Stopwatch.GetTimestamp();
            }
            else if ((Stopwatch.GetTimestamp() - quietSince)
                / (double)Stopwatch.Frequency >= quietSeconds)
            {
                return true;
            }
            Thread.Sleep(25);
        }
        return false;
    }
}
'@
}

Write-Host "== provider preflight: acquiring $QuietSeconds continuous seconds of desktop quiet =="
$transitions = 0
$unavailable = 0
$quiet = [AgentAccessQuietReadOnlyV1]::Wait(
    $QuietSeconds, $MaxWaitSeconds, [ref]$transitions, [ref]$unavailable)
if (-not $quiet) {
    throw "NOT_RUN_ENVIRONMENT_NOT_QUIET: no pre-dispatch quiet window; transitions=$transitions unavailable=$unavailable"
}
Write-Host "PASS pre-dispatch quiet window; earlier transitions=$transitions unavailable=$unavailable"
