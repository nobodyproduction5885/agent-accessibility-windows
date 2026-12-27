using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace AgentAccess.Windows;

// Same protected current-user DACL, byte-mode, non-inheritance and remote
// rejection pattern as ExternalNamedPipeFactory; one private local child only.
internal static class ActionWorkerPipeFactory
{
    internal static NamedPipeServerStream Create(string name)
    {
        if (!name.StartsWith("agentaccess-action-", StringComparison.Ordinal)
            || name.Length != 51 || !name[19..].All(Uri.IsHexDigit))
        {
            throw new ArgumentException("ACTION_WORKER_PIPE_NAME_INVALID", nameof(name));
        }
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        var sid = identity.User ?? throw new InvalidOperationException("ACTION_WORKER_USER_INVALID");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(sid);
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        var descriptor = security.GetSecurityDescriptorBinaryForm();
        var pointer = Marshal.AllocHGlobal(descriptor.Length);
        try
        {
            Marshal.Copy(descriptor, 0, pointer, descriptor.Length);
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = pointer,
                InheritHandle = false
            };
            var handle = CreateNamedPipe($@"\\.\pipe\{name}",
                0x00000003 | 0x40000000 | 0x80000000 | 0x00080000,
                0x00000008, 1, 64 * 1024, 64 * 1024, 0, ref attributes);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, "The private action pipe could not be created.");
            }
            try
            {
                return new NamedPipeServerStream(PipeDirection.InOut,
                    isAsync: true, isConnected: false, handle);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Length;
        internal IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        internal bool InheritHandle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode,
        uint pipeMode, uint instances, uint outBuffer, uint inBuffer,
        uint timeout, ref SecurityAttributes attributes);
}
