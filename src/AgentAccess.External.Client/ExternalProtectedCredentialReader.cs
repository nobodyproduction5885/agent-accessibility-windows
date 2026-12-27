using System.Runtime.InteropServices;
using System.Text;
using AgentAccess.Credentials;
using AgentAccess.External.Protocol;

namespace AgentAccess.External.Client;

public static class ExternalProtectedCredentialReader
{
    private const uint CredentialTypeGeneric = 1;
    private const uint CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: true);

    public static string TargetForClient(string clientId)
    {
        try
        {
            return AgentAccessCredentialTargetPolicy.TargetForClient(clientId);
        }
        catch (AgentAccessCredentialException ex)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_CREDENTIAL_CLIENT_INVALID",
                "The protected credential client identity is invalid.",
                ex);
        }
    }

    public static string ReadExact(
        string clientId,
        string credentialTarget)
    {
        var expectedTarget = TargetForClient(clientId);
        if (!string.Equals(
                expectedTarget,
                credentialTarget,
                StringComparison.Ordinal))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_CREDENTIAL_TARGET_MISMATCH",
                "The protected credential target does not match the exact client.");
        }

        var windowsTarget = AgentAccessCredentialTargetPolicy
            .WindowsTargetForTarget(expectedTarget);
        if (!CredRead(
                windowsTarget,
                CredentialTypeGeneric,
                flags: 0,
                out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            throw new ExternalProtocolException(
                error == ErrorNotFound
                    ? "EXTERNAL_CREDENTIAL_NOT_FOUND"
                    : "EXTERNAL_CREDENTIAL_UNAVAILABLE",
                error == ErrorNotFound
                    ? "The protected AgentAccess credential was not found."
                    : "The protected AgentAccess credential is unavailable.");
        }

        if (pointer == IntPtr.Zero)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_CREDENTIAL_UNAVAILABLE",
                "The protected AgentAccess credential is unavailable.");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(
                pointer);
            if (credential.Type != CredentialTypeGeneric
                || credential.Persist != CredentialPersistLocalMachine
                || !string.Equals(
                    credential.TargetName,
                    windowsTarget,
                    StringComparison.Ordinal)
                || !string.Equals(
                    credential.UserName,
                    clientId,
                    StringComparison.Ordinal)
                || credential.CredentialBlob == IntPtr.Zero
                || credential.CredentialBlobSize is 0
                    or > AgentAccessCredentialConstants.MaximumSecretBytes
                || credential.AttributeCount != 0)
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_CREDENTIAL_INVALID",
                    "The protected AgentAccess credential record is invalid.");
            }

            var bytes = new byte[
                checked((int)credential.CredentialBlobSize)];
            try
            {
                Marshal.Copy(
                    credential.CredentialBlob,
                    bytes,
                    startIndex: 0,
                    bytes.Length);
                var secret = StrictUtf8.GetString(bytes);
                if (string.IsNullOrWhiteSpace(secret)
                    || secret.Length
                        > ExternalProtocolConstants.MaximumSecretLength
                    || secret.Any(char.IsControl))
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_CREDENTIAL_INVALID",
                        "The protected AgentAccess credential secret is invalid.");
                }

                return secret;
            }
            catch (DecoderFallbackException ex)
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_CREDENTIAL_INVALID",
                    "The protected AgentAccess credential secret is invalid.",
                    ex);
            }
            finally
            {
                Array.Clear(bytes);
            }
        }
        finally
        {
            CredFree(pointer);
        }
    }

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

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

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
}
