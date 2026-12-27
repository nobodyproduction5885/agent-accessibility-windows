using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace AgentAccess.External.Server;

public interface IExternalNamedPipeFactory
{
    NamedPipeServerStream Create();

    string CurrentUserSid { get; }
}

public sealed class ExternalNamedPipeFactory : IExternalNamedPipeFactory
{
    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint FileFlagWriteThrough = 0x80000000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeRejectRemoteClients = 0x00000008;

    private readonly ExternalGatewayOptions _options;
    private readonly SecurityIdentifier _userSid;
    private readonly PipeSecurity _security;

    public ExternalNamedPipeFactory(ExternalGatewayOptions options)
    {
        _options = options.Validate();
        using var identity = WindowsIdentity.GetCurrent(
            TokenAccessLevels.Query);
        _userSid = identity.User
            ?? throw new InvalidOperationException(
                "The current Windows user SID is unavailable.");
        _security = new PipeSecurity();
        _security.SetAccessRuleProtection(
            isProtected: true,
            preserveInheritance: false);
        _security.SetOwner(_userSid);
        _security.AddAccessRule(new PipeAccessRule(
            _userSid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
    }

    public string CurrentUserSid => _userSid.Value;

    public NamedPipeServerStream Create()
    {
        var descriptor = _security.GetSecurityDescriptorBinaryForm();
        var descriptorPointer = Marshal.AllocHGlobal(descriptor.Length);
        try
        {
            Marshal.Copy(
                descriptor,
                startIndex: 0,
                descriptorPointer,
                descriptor.Length);
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptorPointer,
                InheritHandle = false
            };
            var handle = CreateNamedPipe(
                $@"\\.\pipe\{_options.PipeName}",
                PipeAccessDuplex
                    | FileFlagOverlapped
                    | FileFlagWriteThrough,
                PipeTypeByte
                    | PipeReadModeByte
                    | PipeWait
                    | PipeRejectRemoteClients,
                checked((uint)_options.MaximumConnections),
                64 * 1024,
                64 * 1024,
                defaultTimeout: 0,
                ref attributes);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(
                    error,
                    $"The protected local external pipe could not be created (Win32 {error}).");
            }

            try
            {
                var pipe = new NamedPipeServerStream(
                    PipeDirection.InOut,
                    isAsync: true,
                    isConnected: false,
                    handle);
                pipe.ReadMode = PipeTransmissionMode.Byte;
                return pipe;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(descriptorPointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool InheritHandle;
    }

    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateNamedPipeW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(
        string name,
        uint openMode,
        uint pipeMode,
        uint maximumInstances,
        uint outBufferSize,
        uint inBufferSize,
        uint defaultTimeout,
        ref SecurityAttributes securityAttributes);
}
