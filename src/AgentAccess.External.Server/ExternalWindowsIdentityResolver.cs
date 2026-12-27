using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace AgentAccess.External.Server;

public sealed record ExternalObservedWindowsIdentity(
    string UserSid,
    int ProcessId,
    DateTime ProcessStartTimeUtc,
    string? ExecutablePath,
    string? ExecutableSha256 = null);

public interface IExternalWindowsIdentityResolver
{
    ExternalObservedWindowsIdentity Resolve(
        NamedPipeServerStream pipe);

    Task<ExternalObservedWindowsIdentity> AddExecutableHashAsync(
        ExternalObservedWindowsIdentity identity,
        CancellationToken cancellationToken);
}

public sealed class ExternalWindowsIdentityResolver :
    IExternalWindowsIdentityResolver
{
    public ExternalObservedWindowsIdentity Resolve(
        NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        if (!pipe.IsConnected)
        {
            throw new InvalidOperationException(
                "The external pipe is not connected.");
        }

        string? sid = null;
        pipe.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(
                TokenAccessLevels.Query);
            sid = identity.User?.Value;
        });
        if (string.IsNullOrWhiteSpace(sid))
        {
            throw new InvalidOperationException(
                "The connected Windows user SID is unavailable.");
        }

        if (!NativeMethods.GetNamedPipeClientProcessId(
                pipe.SafePipeHandle,
                out var processIdValue)
            || processIdValue == 0
            || processIdValue > int.MaxValue)
        {
            throw new InvalidOperationException(
                "The connected Windows client process ID is unavailable.");
        }

        var processId = checked((int)processIdValue);
        using var process = Process.GetProcessById(processId);
        var startTime = process.StartTime.ToUniversalTime();
        string? executablePath = null;
        try
        {
            executablePath = process.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                executablePath = Path.GetFullPath(executablePath);
            }
        }
        catch (Exception ex) when (ex is
            System.ComponentModel.Win32Exception
            or InvalidOperationException
            or NotSupportedException)
        {
            executablePath = null;
        }

        if (process.HasExited
            || process.StartTime.ToUniversalTime() != startTime)
        {
            throw new InvalidOperationException(
                "The connected Windows client process changed during identity resolution.");
        }

        return new ExternalObservedWindowsIdentity(
            sid,
            processId,
            startTime,
            executablePath);
    }

    public async Task<ExternalObservedWindowsIdentity>
        AddExecutableHashAsync(
            ExternalObservedWindowsIdentity identity,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(identity.ExecutablePath))
        {
            return identity;
        }

        await using var stream = new FileStream(
            identity.ExecutablePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha256 = SHA256.Create();
        var hash = await sha256.ComputeHashAsync(
            stream,
            cancellationToken).ConfigureAwait(false);

        using var process = Process.GetProcessById(identity.ProcessId);
        if (process.HasExited
            || process.StartTime.ToUniversalTime()
                != identity.ProcessStartTimeUtc)
        {
            throw new InvalidOperationException(
                "The connected Windows client process changed while its executable was hashed.");
        }

        return identity with
        {
            ExecutableSha256 = Convert.ToHexString(hash)
                .ToLowerInvariant()
        };
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeClientProcessId(
            SafePipeHandle pipe,
            out uint clientProcessId);
    }
}
