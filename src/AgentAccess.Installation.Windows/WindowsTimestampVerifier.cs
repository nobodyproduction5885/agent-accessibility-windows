using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed record WindowsTimestampResult(
    bool Trusted,
    string Code,
    string? SignerThumbprint = null,
    DateTimeOffset? TimestampUtc = null);

public sealed class WindowsTimestampVerifier
{
    private const string Rfc3161TimestampAttributeOid =
        "1.3.6.1.4.1.311.3.3.1";
    private readonly WindowsRevocationVerifier _revocationVerifier;

    public WindowsTimestampVerifier(
        WindowsRevocationVerifier? revocationVerifier = null)
    {
        _revocationVerifier = revocationVerifier
            ?? new WindowsRevocationVerifier();
    }

    public Task<WindowsTimestampResult> VerifyAsync(
        string filePath,
        WindowsProductionTrustContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var signedCms = AuthenticodeSignedCmsReader.Read(filePath);
            return VerifySignedCmsAsync(
                signedCms,
                context,
                cancellationToken);
        }
        catch (Exception ex) when (ex is CryptographicException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return Task.FromResult(Failed(
                "RELEASE_TIMESTAMP_MALFORMED"));
        }
    }

    public async Task<WindowsTimestampResult> VerifyDetachedRfc3161SignatureAsync(
        ReadOnlyMemory<byte> signature,
        string? timestampTokenBase64,
        WindowsProductionTrustContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(timestampTokenBase64))
        {
            return Failed("RELEASE_TIMESTAMP_MISSING");
        }

        try
        {
            var encodedToken = Convert.FromBase64String(
                timestampTokenBase64);
            if (encodedToken.Length is < 1
                or > AgentAccessInstallationVersion.MaximumManifestBytes
                || !Rfc3161TimestampToken.TryDecode(
                    encodedToken,
                    out var token,
                    out var bytesConsumed)
                || token is null
                || bytesConsumed != encodedToken.Length)
            {
                return Failed("RELEASE_TIMESTAMP_MALFORMED");
            }

            var tokenCms = token.AsSignedCms();
            var candidates = new X509Certificate2Collection();
            candidates.AddRange(context.ExtraCertificates);
            candidates.AddRange(tokenCms.Certificates);
            if (!token.VerifySignatureForData(
                    signature.Span,
                    out var timestampSigner,
                    candidates)
                || timestampSigner is null)
            {
                timestampSigner?.Dispose();
                return Failed("RELEASE_TIMESTAMP_DIGEST_MISMATCH");
            }

            using (timestampSigner)
            {
                return await ValidateTrustedTimestampAsync(
                    token,
                    timestampSigner,
                    candidates,
                    context,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is CryptographicException
            or FormatException
            or ArgumentException)
        {
            return Failed("RELEASE_TIMESTAMP_MALFORMED");
        }
    }

    public async Task<WindowsTimestampResult> VerifySignedCmsAsync(
        SignedCms signedCms,
        WindowsProductionTrustContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signedCms);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (signedCms.SignerInfos.Count != 1)
            {
                return Failed("RELEASE_TIMESTAMP_MALFORMED");
            }
            var signerInfo = signedCms.SignerInfos[0];
            signerInfo.CheckSignature(verifySignatureOnly: true);
            var matchingAttributes = signerInfo.UnsignedAttributes
                .Cast<CryptographicAttributeObject>()
                .Where(value => string.Equals(
                    value.Oid?.Value,
                    Rfc3161TimestampAttributeOid,
                    StringComparison.Ordinal))
                .ToArray();
            if (matchingAttributes.Length == 0)
            {
                return Failed("RELEASE_TIMESTAMP_MISSING");
            }
            if (matchingAttributes.Length != 1
                || matchingAttributes[0].Values.Count != 1)
            {
                return Failed("RELEASE_TIMESTAMP_MALFORMED");
            }

            var encodedToken = matchingAttributes[0].Values[0].RawData;
            if (!Rfc3161TimestampToken.TryDecode(
                    encodedToken,
                    out var token,
                    out var bytesConsumed)
                || token is null
                || bytesConsumed != encodedToken.Length)
            {
                return Failed("RELEASE_TIMESTAMP_MALFORMED");
            }

            var tokenCms = token.AsSignedCms();
            var candidates = new X509Certificate2Collection();
            candidates.AddRange(signedCms.Certificates);
            candidates.AddRange(tokenCms.Certificates);
            if (!token.VerifySignatureForSignerInfo(
                    signerInfo,
                    out var timestampSigner,
                    candidates)
                || timestampSigner is null)
            {
                timestampSigner?.Dispose();
                return Failed("RELEASE_TIMESTAMP_DIGEST_MISMATCH");
            }
            using (timestampSigner)
            {
                return await ValidateTrustedTimestampAsync(
                    token,
                    timestampSigner,
                    candidates,
                    context,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is CryptographicException
            or FormatException
            or ArgumentException)
        {
            return Failed("RELEASE_TIMESTAMP_MALFORMED");
        }
    }

    private async Task<WindowsTimestampResult> ValidateTrustedTimestampAsync(
        Rfc3161TimestampToken token,
        X509Certificate2 timestampSigner,
        X509Certificate2Collection candidates,
        WindowsProductionTrustContext context,
        CancellationToken cancellationToken)
    {
        var digest = token.TokenInfo.HashAlgorithmId.Value switch
        {
            WindowsCertificatePolicyVerifier.Sha256Oid => "sha256",
            "2.16.840.1.101.3.4.2.2" => "sha384",
            "2.16.840.1.101.3.4.2.3" => "sha512",
            _ => null
        };
        if (digest is null
            || !context.Policy.AllowedDigestAlgorithms.Contains(
                digest,
                StringComparer.OrdinalIgnoreCase))
        {
            return Failed("RELEASE_TIMESTAMP_DIGEST_ALGORITHM_REJECTED");
        }

        var timestamp = token.TokenInfo.Timestamp.ToUniversalTime();
        var now = context.UtcNow;
        if (timestamp > now + TimeSpan.FromSeconds(
                context.Policy.Timestamp.MaximumFutureSkewSeconds))
        {
            return Failed("RELEASE_TIMESTAMP_FUTURE");
        }
        if (now - timestamp > TimeSpan.FromDays(
                context.Policy.Timestamp.MaximumAgeDays))
        {
            return Failed("RELEASE_TIMESTAMP_TOO_OLD");
        }
        if (timestamp < context.Policy.EffectiveAtUtc
            || context.Policy.RetiresAtUtc is not null
                && timestamp >= context.Policy.RetiresAtUtc)
        {
            return Failed("RELEASE_TIMESTAMP_POLICY_TIME_REJECTED");
        }

        var chainDecision = WindowsCertificatePolicyVerifier.Verify(
            timestampSigner,
            context,
            timestampSigner.Subject,
            context.Policy.Timestamp.AllowedAuthorityThumbprints,
            [WindowsCertificatePolicyVerifier.TimestampingEkuOid],
            timestamp,
            candidates);
        if (!chainDecision.Trusted
            || !context.Policy.Timestamp.AllowedAuthoritySubjects.Contains(
                timestampSigner.Subject,
                StringComparer.OrdinalIgnoreCase))
        {
            return Failed(chainDecision.Trusted
                ? "RELEASE_TIMESTAMP_SIGNER_REJECTED"
                : chainDecision.Code);
        }

        var emergency = context.EvaluateEmergencyRevocation(
            timestampSigner.Thumbprint);
        if (!emergency.Trusted)
        {
            return Failed(emergency.Code);
        }

        var revocation = await _revocationVerifier.VerifyAsync(
            timestampSigner,
            context,
            WindowsCertificatePolicyVerifier.TimestampingEkuOid,
            candidates,
            cancellationToken,
            verificationTimeUtc: timestamp).ConfigureAwait(false);
        if (!revocation.Trusted)
        {
            return Failed(revocation.Code);
        }

        return new WindowsTimestampResult(
            true,
            "RELEASE_TIMESTAMP_TRUSTED",
            WindowsCertificatePolicyVerifier.NormalizeHex(
                timestampSigner.Thumbprint),
            timestamp);
    }

    private static WindowsTimestampResult Failed(string code) =>
        new(false, code);
}

internal static class AuthenticodeSignedCmsReader
{
    private const int MaximumSignatureBytes = 4 * 1024 * 1024;
    private const ushort Pe32Magic = 0x10b;
    private const ushort Pe32PlusMagic = 0x20b;
    private const ushort WinCertificateRevision2 = 0x0200;
    private const ushort WinCertificatePkcsSignedData = 0x0002;

    internal static SignedCms Read(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var stream = new FileStream(
            Path.GetFullPath(filePath),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.RandomAccess);
        if (stream.Length < 64)
        {
            throw Invalid();
        }

        Span<byte> buffer = stackalloc byte[8];
        ReadExactly(stream, 0x3c, buffer[..4]);
        var peOffset = BinaryPrimitives.ReadInt32LittleEndian(buffer[..4]);
        if (peOffset < 64 || peOffset > stream.Length - 24)
        {
            throw Invalid();
        }
        ReadExactly(stream, peOffset, buffer[..4]);
        if (!buffer[..4].SequenceEqual("PE\0\0"u8))
        {
            throw Invalid();
        }

        ReadExactly(stream, peOffset + 20, buffer[..2]);
        var optionalHeaderSize =
            BinaryPrimitives.ReadUInt16LittleEndian(buffer[..2]);
        var optionalHeaderOffset = peOffset + 24L;
        if (optionalHeaderSize < 136
            || optionalHeaderOffset + optionalHeaderSize > stream.Length)
        {
            throw Invalid();
        }
        ReadExactly(stream, optionalHeaderOffset, buffer[..2]);
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(buffer[..2]);
        var dataDirectoryOffset = magic switch
        {
            Pe32Magic => 96,
            Pe32PlusMagic => 112,
            _ => throw Invalid()
        };
        var securityDirectoryOffset = optionalHeaderOffset
            + dataDirectoryOffset
            + 4 * 8;
        if (securityDirectoryOffset + 8
            > optionalHeaderOffset + optionalHeaderSize)
        {
            throw Invalid();
        }

        ReadExactly(stream, securityDirectoryOffset, buffer);
        var certificateOffset =
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[..4]);
        var certificateTableSize =
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        if (certificateOffset == 0
            || certificateTableSize < 8
            || certificateTableSize > MaximumSignatureBytes
            || certificateOffset + certificateTableSize > stream.Length)
        {
            throw Invalid();
        }

        ReadExactly(stream, certificateOffset, buffer);
        var certificateLength =
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[..4]);
        var revision = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(4, 2));
        var certificateType = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(6, 2));
        if (certificateLength <= 8
            || certificateLength > certificateTableSize
            || certificateLength > MaximumSignatureBytes
            || revision != WinCertificateRevision2
            || certificateType != WinCertificatePkcsSignedData)
        {
            throw Invalid();
        }

        var alignedLength = (certificateLength + 7u) & ~7u;
        if (alignedLength != certificateTableSize)
        {
            throw Invalid();
        }
        var encoded = new byte[checked((int)certificateLength - 8)];
        ReadExactly(stream, certificateOffset + 8, encoded);
        var signedCms = new SignedCms();
        signedCms.Decode(encoded);
        return signedCms;
    }

    private static void ReadExactly(
        FileStream stream,
        long offset,
        Span<byte> buffer)
    {
        stream.Position = offset;
        stream.ReadExactly(buffer);
    }

    private static CryptographicException Invalid() =>
        new("The Authenticode signature container is invalid.");
}
