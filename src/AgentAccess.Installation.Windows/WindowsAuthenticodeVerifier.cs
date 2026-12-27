using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed class WindowsAuthenticodeVerifier :
    AgentAccess.Installation.IAuthenticodeVerifier,
    AgentAccess.Installation.IReleaseTrustPolicyEvaluator
{
    private static readonly Guid ActionGenericVerifyV2 =
        new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckChainExcludeRoot = 0x00000080;
    private const int CertEUntrustedRoot = unchecked((int)0x800B0109);

    private readonly WindowsProductionTrustContext? _productionContext;
    private readonly WindowsTimestampVerifier _timestampVerifier;
    private readonly WindowsRevocationVerifier _revocationVerifier;

    public WindowsAuthenticodeVerifier(
        WindowsProductionTrustContext? productionContext = null,
        WindowsTimestampVerifier? timestampVerifier = null,
        WindowsRevocationVerifier? revocationVerifier = null)
    {
        _productionContext = productionContext;
        _revocationVerifier = revocationVerifier
            ?? new WindowsRevocationVerifier();
        _timestampVerifier = timestampVerifier
            ?? new WindowsTimestampVerifier(_revocationVerifier);
    }

    public ReleaseTrustDecision EvaluatePolicy(string productVersion) =>
        _productionContext is null
            ? new ReleaseTrustDecision(
                true,
                "RELEASE_DEVELOPMENT_PROFILE",
                "development")
            : _productionContext.EvaluatePolicy(productVersion);

    public async Task<AgentAccess.Installation.AuthenticodeResult> VerifyAsync(
        string filePath,
        SignerPolicy policy,
        PackageFileRole role,
        CancellationToken cancellationToken = default)
    {
        InstallationValidators.ValidateSignerPolicy(policy);
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(filePath)
            || !policy.AuthenticodeRequiredRoles.Contains(role))
        {
            return Failed("INSTALLATION_AUTHENTICODE_REQUIRED");
        }

        var pathPointer = Marshal.StringToCoTaskMemUni(Path.GetFullPath(filePath));
        var fileInfo = new WinTrustFileInfo
        {
            StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            FilePath = pathPointer
        };
        var fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var action = ActionGenericVerifyV2;
        var data = new WinTrustData
        {
            StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
            UiChoice = WtdUiNone,
            RevocationChecks = WtdRevokeNone,
            UnionChoice = WtdChoiceFile,
            File = fileInfoPointer,
            StateAction = WtdStateActionVerify,
            ProviderFlags = policy.Profile == SigningProfile.Development
                && policy.RequireOnlineRevocation
                ? WtdRevocationCheckChainExcludeRoot
                : 0
        };
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);
            var result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            if (result != 0
                && !(policy.Profile == SigningProfile.Development
                    && result == CertEUntrustedRoot))
            {
                return Failed("INSTALLATION_AUTHENTICODE_UNTRUSTED");
            }

            using var certificate = LoadSignerCertificate(data.StateData);
            var thumbprint = NormalizeHex(certificate.Thumbprint);
            if (!policy.AllowedCertificateThumbprints.Any(value =>
                    string.Equals(NormalizeHex(value), thumbprint, StringComparison.Ordinal))
                || !string.Equals(
                    certificate.Subject,
                    policy.PublisherSubject,
                    StringComparison.OrdinalIgnoreCase))
            {
                return Failed("INSTALLATION_AUTHENTICODE_SIGNER_REJECTED");
            }

            if (policy.Profile == SigningProfile.Development)
            {
                if (policy.RequireTimestamp)
                {
                    return Failed(
                        "INSTALLATION_AUTHENTICODE_TIMESTAMP_REQUIRED");
                }
                return new AgentAccess.Installation.AuthenticodeResult(
                    true,
                    thumbprint,
                    Timestamped: false);
            }

            return await VerifyProductionAsync(
                filePath,
                certificate,
                thumbprint,
                policy,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CryptographicException
            or FileNotFoundException
            or ArgumentException)
        {
            return Failed("INSTALLATION_AUTHENTICODE_UNTRUSTED");
        }
        finally
        {
            if (data.StateData != IntPtr.Zero)
            {
                data.StateAction = WtdStateActionClose;
                _ = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            }
            Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPointer);
            Marshal.FreeHGlobal(fileInfoPointer);
            Marshal.FreeCoTaskMem(pathPointer);
        }
    }

    private async Task<AgentAccess.Installation.AuthenticodeResult>
        VerifyProductionAsync(
            string filePath,
            X509Certificate2 certificate,
            string thumbprint,
            SignerPolicy installationPolicy,
            CancellationToken cancellationToken)
    {
        var context = _productionContext;
        if (context is null
            || !installationPolicy.RequireTimestamp
            || !installationPolicy.RequireOnlineRevocation
            || !string.Equals(
                installationPolicy.PolicyId,
                context.Policy.PolicyId,
                StringComparison.Ordinal)
            || !string.Equals(
                installationPolicy.PublisherSubject,
                context.Policy.PublisherSubject,
                StringComparison.OrdinalIgnoreCase)
            || installationPolicy.AllowedCertificateThumbprints.Count
                != context.Policy.AllowedCertificateThumbprints.Count
            || installationPolicy.AllowedCertificateThumbprints.Any(value =>
                !context.Policy.AllowedCertificateThumbprints.Any(expected =>
                    string.Equals(
                        NormalizeHex(value),
                        NormalizeHex(expected),
                        StringComparison.Ordinal))))
        {
            return Failed("INSTALLATION_PRODUCTION_POLICY_REQUIRED");
        }

        SignedCms signedCms;
        try
        {
            signedCms = AuthenticodeSignedCmsReader.Read(filePath);
        }
        catch (Exception ex) when (ex is CryptographicException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return Failed("INSTALLATION_AUTHENTICODE_SIGNATURE_MALFORMED");
        }
        if (signedCms.SignerInfos.Count != 1)
        {
            return Failed("INSTALLATION_AUTHENTICODE_MIXED_SIGNATURE");
        }
        var signerInfo = signedCms.SignerInfos[0];
        try
        {
            signerInfo.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException)
        {
            return Failed("INSTALLATION_AUTHENTICODE_UNTRUSTED");
        }
        if (signerInfo.Certificate is null
            || !string.Equals(
                NormalizeHex(signerInfo.Certificate.Thumbprint),
                thumbprint,
                StringComparison.Ordinal)
            || !string.Equals(
                signerInfo.DigestAlgorithm.Value,
                WindowsCertificatePolicyVerifier.Sha256Oid,
                StringComparison.Ordinal)
            || !context.Policy.AllowedDigestAlgorithms.Contains(
                "sha256",
                StringComparer.OrdinalIgnoreCase))
        {
            return Failed("INSTALLATION_AUTHENTICODE_DIGEST_REJECTED");
        }

        var timestamp = await _timestampVerifier.VerifySignedCmsAsync(
            signedCms,
            context,
            cancellationToken).ConfigureAwait(false);
        if (!timestamp.Trusted || timestamp.TimestampUtc is null)
        {
            return Failed(timestamp.Code);
        }

        var certificateDecision = WindowsCertificatePolicyVerifier.Verify(
            certificate,
            context,
            context.Policy.PublisherSubject,
            context.Policy.AllowedCertificateThumbprints,
            context.Policy.RequiredEnhancedKeyUsageOids,
            timestamp.TimestampUtc.Value,
            signedCms.Certificates);
        if (!certificateDecision.Trusted)
        {
            return Failed(certificateDecision.Code);
        }

        var emergency = context.EvaluateEmergencyRevocation(thumbprint);
        if (!emergency.Trusted)
        {
            return Failed(emergency.Code);
        }
        var revocation = await _revocationVerifier.VerifyAsync(
            certificate,
            context,
            WindowsCertificatePolicyVerifier.CodeSigningEkuOid,
            signedCms.Certificates,
            cancellationToken,
            verificationTimeUtc: timestamp.TimestampUtc.Value)
            .ConfigureAwait(false);
        if (!revocation.Trusted)
        {
            return Failed(revocation.Code);
        }

        return new AgentAccess.Installation.AuthenticodeResult(
            true,
            thumbprint,
            Timestamped: true,
            TimestampSignerIdentity: timestamp.SignerThumbprint,
            TrustedSigningTimeUtc: timestamp.TimestampUtc,
            ReleaseTrust: new ReleaseTrustDecision(
                true,
                "RELEASE_PRODUCTION_TRUSTED",
                context.Policy.PolicyId,
                thumbprint,
                timestamp.TimestampUtc,
                context.State.HighestRevocationRevision));
    }

    private static AgentAccess.Installation.AuthenticodeResult Failed(string code) =>
        new(false, "untrusted", false, code);

    private static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

    private static X509Certificate2 LoadSignerCertificate(IntPtr stateData)
    {
        var providerData = WTHelperProvDataFromStateData(stateData);
        var signer = providerData == IntPtr.Zero
            ? IntPtr.Zero
            : WTHelperGetProvSignerFromChain(
                providerData,
                0,
                false,
                0);
        var providerCertificate = signer == IntPtr.Zero
            ? IntPtr.Zero
            : WTHelperGetProvCertFromChain(signer, 0);
        if (providerCertificate == IntPtr.Zero)
        {
            throw new CryptographicException(
                "The Authenticode signer certificate is unavailable.");
        }

        var provider = Marshal.PtrToStructure<CryptProviderCertificate>(
            providerCertificate);
        var context = Marshal.PtrToStructure<CertificateContext>(provider.Certificate);
        var encoded = new byte[checked((int)context.EncodedCertificateLength)];
        Marshal.Copy(context.EncodedCertificate, encoded, 0, encoded.Length);
        return X509CertificateLoader.LoadCertificate(encoded);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CryptProviderCertificate
    {
        public uint StructSize;
        public IntPtr Certificate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CertificateContext
    {
        public uint EncodingType;
        public IntPtr EncodedCertificate;
        public uint EncodedCertificateLength;
        public IntPtr CertificateInfo;
        public IntPtr CertificateStore;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WinVerifyTrust(
        IntPtr windowHandle,
        ref Guid actionId,
        ref WinTrustData trustData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(
        IntPtr providerData,
        uint signerIndex,
        [MarshalAs(UnmanagedType.Bool)] bool counterSigner,
        uint counterSignerIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(
        IntPtr signer,
        uint certificateIndex);
}
