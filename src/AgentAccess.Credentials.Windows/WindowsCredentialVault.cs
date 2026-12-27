using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Credentials.Windows;

public sealed class WindowsCredentialVault : ICredentialVault
{
    private const uint Generic = 1;
    private const uint PersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public async Task WriteAsync(
        CredentialDescriptor descriptor,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        cancellationToken.ThrowIfCancellationRequested();
        var clientId = AgentAccessCredentialTargetPolicy.NormalizeClientId(
            descriptor.ClientId);
        var target = AgentAccessCredentialTargetPolicy.TargetForClient(clientId);
        if (!string.Equals(descriptor.Target, target, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(descriptor.Purpose)
            || descriptor.Purpose.Length > 120
            || descriptor.Purpose.Any(char.IsControl)
            || !IsCanonicalSecret(secret.Span))
        {
            throw Failure("CREDENTIAL_RECORD_INVALID");
        }

        var blob = secret.ToArray();
        var pointer = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, pointer, blob.Length);
            var credential = new NativeCredential
            {
                Type = Generic,
                TargetName = AgentAccessCredentialTargetPolicy
                    .WindowsTargetForTarget(target),
                CredentialBlobSize = checked((uint)blob.Length),
                CredentialBlob = pointer,
                Persist = PersistLocalMachine,
                UserName = clientId,
                Comment = descriptor.Purpose
            };
            if (!CredWrite(ref credential, 0))
            {
                throw NativeFailure("CREDENTIAL_WRITE_FAILED");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(blob);
            var zeros = new byte[secret.Length];
            try
            {
                Marshal.Copy(zeros, 0, pointer, zeros.Length);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(zeros);
                Marshal.FreeHGlobal(pointer);
            }
        }

        using var stored = await ReadAsync(target, cancellationToken)
            .ConfigureAwait(false);
        if (stored is null
            || !CryptographicOperations.FixedTimeEquals(
                stored.Bytes.Span,
                secret.Span))
        {
            await DeleteAsync(target, CancellationToken.None)
                .ConfigureAwait(false);
            throw Failure("CREDENTIAL_READBACK_MISMATCH");
        }
    }

    public Task<CredentialSecret?> ReadAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clientId = AgentAccessCredentialTargetPolicy.ClientIdFromTarget(target);
        var nativeTarget = AgentAccessCredentialTargetPolicy
            .WindowsTargetForClient(clientId);
        if (!CredRead(nativeTarget, Generic, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return Task.FromResult<CredentialSecret?>(null);
            }
            throw NativeFailure("CREDENTIAL_READ_FAILED", error);
        }

        if (pointer == IntPtr.Zero)
        {
            throw Failure("CREDENTIAL_READ_FAILED");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            ValidateNativeRecord(credential, nativeTarget, clientId);
            var bytes = new byte[checked((int)credential.CredentialBlobSize)];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                if (!IsCanonicalSecret(bytes))
                {
                    throw Failure("CREDENTIAL_SECRET_INVALID");
                }
                return Task.FromResult<CredentialSecret?>(
                    new CredentialSecret(bytes));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public Task DeleteAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var nativeTarget = AgentAccessCredentialTargetPolicy
            .WindowsTargetForTarget(target);
        if (!CredDelete(nativeTarget, Generic, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
            {
                throw NativeFailure("CREDENTIAL_DELETE_FAILED", error);
            }
        }
        return Task.CompletedTask;
    }

    private static void ValidateNativeRecord(
        NativeCredential credential,
        string expectedTarget,
        string expectedClientId)
    {
        if (credential.Type != Generic
            || credential.Persist != PersistLocalMachine
            || !string.Equals(
                credential.TargetName,
                expectedTarget,
                StringComparison.Ordinal)
            || !string.Equals(
                credential.UserName,
                expectedClientId,
                StringComparison.Ordinal)
            || credential.CredentialBlob == IntPtr.Zero
            || credential.CredentialBlobSize is < 16
                or > AgentAccessCredentialConstants.MaximumSecretBytes
            || credential.AttributeCount != 0)
        {
            throw Failure("CREDENTIAL_RECORD_INVALID");
        }
    }

    private static bool IsCanonicalSecret(ReadOnlySpan<byte> secret)
    {
        if (secret.Length is < 16
            or > AgentAccessCredentialConstants.MaximumSecretBytes)
        {
            return false;
        }
        try
        {
            return AgentAccessCredentialTargetPolicy.IsSecret(
                StrictUtf8.GetString(secret));
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static AgentAccessCredentialException NativeFailure(
        string code,
        int? nativeError = null) =>
        new(
            code,
            "The Windows-protected credential operation failed closed.",
            new Win32Exception(nativeError ?? Marshal.GetLastWin32Error()));

    private static AgentAccessCredentialException Failure(string code) =>
        new(code, "The Windows-protected credential operation failed closed.");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? TargetName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? UserName;
    }

    [DllImport(
        "advapi32.dll",
        EntryPoint = "CredWriteW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(
        [In] ref NativeCredential credential,
        uint flags);

    [DllImport(
        "advapi32.dll",
        EntryPoint = "CredReadW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(
        string target,
        uint type,
        uint flags,
        out IntPtr credential);

    [DllImport(
        "advapi32.dll",
        EntryPoint = "CredDeleteW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(
        string target,
        uint type,
        uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
