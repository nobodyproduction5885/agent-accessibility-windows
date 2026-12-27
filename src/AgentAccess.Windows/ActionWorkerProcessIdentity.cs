using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgentAccess.Core;
using Microsoft.Win32.SafeHandles;

namespace AgentAccess.Windows;

// Fixed package dependency closure. Handles deny replacement until child exit.
internal sealed class ActionWorkerPackageLease : IDisposable
{
    internal const string WorkerName = "AgentAccess.Action.Worker";
    private static readonly string[] PackageFiles =
    [
        WorkerName + ".exe", WorkerName + ".dll",
        WorkerName + ".deps.json", WorkerName + ".runtimeconfig.json",
        "AgentAccess.Core.dll", "AgentAccess.Provider.Protocol.dll",
        "AgentAccess.Windows.dll", "AgentAccess.Observation.dll",
        "AgentAccess.State.dll", "Interop.UIAutomationClient.dll"
    ];
    private readonly List<(FileStream Stream, byte[] Digest)> _files = [];

    internal ActionWorkerPackageLease(string directory)
    {
        var root = Path.GetFullPath(directory);
        for (var current = new DirectoryInfo(root); current is not null; current = current.Parent)
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("ACTION_WORKER_PACKAGE_INVALID");
            }
        }
        ExecutablePath = Path.Combine(root, WorkerName + ".exe");
        try
        {
            foreach (var name in PackageFiles)
            {
                var file = Path.Combine(root, name);
                if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                {
                    throw new InvalidOperationException("ACTION_WORKER_PACKAGE_INVALID");
                }
                var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                _files.Add((stream, SHA256.HashData(stream)));
            }
            var version = FileVersionInfo.GetVersionInfo(ExecutablePath);
            if (version.ProductName != WorkerName
                || version.ProductVersion?.StartsWith(AgentAccessVersion.Product,
                    StringComparison.Ordinal) != true)
            {
                throw new InvalidOperationException("ACTION_WORKER_PACKAGE_INVALID");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal string ExecutablePath { get; }

    internal void VerifyLaunched(Process child, long startTicks)
    {
        if (child.HasExited || child.StartTime.ToUniversalTime().Ticks != startTicks
            || !string.Equals(ActionWorkerProcessIdentity.Image(child), ExecutablePath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("ACTION_WORKER_IMAGE_INVALID");
        }
        foreach (var (stream, digest) in _files)
        {
            stream.Position = 0;
            if (!CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(stream)))
            {
                throw new InvalidOperationException("ACTION_WORKER_PACKAGE_CHANGED");
            }
        }
    }

    public void Dispose()
    {
        foreach (var (stream, _) in _files) stream.Dispose();
        _files.Clear();
    }
}

internal static class ActionWorkerProcessIdentity
{
    internal static string Image(Process process)
    {
        var image = new StringBuilder(32768);
        var size = (uint)image.Capacity;
        if (!QueryFullProcessImageName(process.SafeHandle, 0, image, ref size))
        {
            throw new InvalidOperationException("ACTION_WORKER_IMAGE_INVALID");
        }
        return Path.GetFullPath(image.ToString());
    }

    internal static void VerifyPeer(PipeStream pipe, int expectedProcessId, bool server)
    {
        var valid = server
            ? GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var processId)
            : GetNamedPipeServerProcessId(pipe.SafePipeHandle, out processId);
        if (!valid || processId != (uint)expectedProcessId)
        {
            throw new InvalidOperationException("ACTION_WORKER_PIPE_IDENTITY_INVALID");
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        StringBuilder image, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
