using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;
using AgentAccess.Installation.Windows;

internal static class WindowsReleaseTrustTests
{
    private const string Rfc3161AttributeOid = "1.3.6.1.4.1.311.3.3.1";
    private const string TstInfoOid = "1.2.840.113549.1.9.16.1.4";
    private const string SigningCertificateV2Oid =
        "1.2.840.113549.1.9.16.2.47";
    private const string TimestampPolicyOid = "1.3.6.1.4.1.311.99.1";
    private static readonly HashAlgorithmName Sha256 =
        HashAlgorithmName.SHA256;

    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("Windows trust accepts production-style chain", ValidProductionChain),
            new("Windows trust rejects wrong root", WrongRoot),
            new("Windows trust rejects missing intermediate", MissingIntermediate),
            new("Windows trust rejects wrong intermediate", WrongIntermediate),
            new("Windows trust rejects signer subject and thumbprint", WrongSignerIdentity),
            new("Windows trust rejects missing code-signing EKU", MissingCodeSigningEku),
            new("Windows trust rejects weak key", WeakKey),
            new("Windows trust rejects expired and future signer", InvalidSignerValidity),
            new("Windows trust rejects altered manifest payload", AlteredManifestPayload),
            new("manifest timestamp fails closed across production matrix", ManifestTimestampMatrix),
            new("manifest timestamp preserves valid expired signer", ManifestTimestampPreservesExpiredSigner),
            new("Windows timestamp accepts RFC3161 token", ValidTimestamp),
            new("Windows timestamp rejects missing token", MissingTimestamp),
            new("Windows timestamp rejects malformed token", MalformedTimestamp),
            new("Windows timestamp rejects wrong digest", WrongTimestampDigest),
            new("Windows timestamp rejects disallowed digest algorithm", DisallowedTimestampDigestAlgorithm),
            new("Windows timestamp rejects wrong signer", WrongTimestampSigner),
            new("Windows timestamp rejects future time", FutureTimestamp),
            new("Windows timestamp rejects untrusted chain", UntrustedTimestampChain),
            new("Windows revocation rejects code signer", RevokedCodeSigner),
            new("Windows revocation rejects timestamp signer", RevokedTimestampSigner),
            new("Windows revocation handles online and offline matrix", RevocationMatrix),
            new("Windows revocation honors cancellation", RevocationCancellation),
            new("release policy rejects unsigned and wrong authority", PolicyAuthenticationFailures),
            new("release policy enforces rotation and retirement", PolicyRotation),
            new("release policy enforces emergency revocation revisions", EmergencyRevocation),
            new("release trust store persists initialization rotation and revocation", PersistentTrustLifecycle),
            new("release trust store rejects deletion rollback and mismatch", PersistentTrustDeletionAndRollback),
            new("release trust store ignores interrupted unpublished transaction", PersistentTrustInterruptedTransaction)
        ]);
    }

    private static async Task ValidProductionChain()
    {
        using var fixture = new SyntheticTrust();
        var result = await fixture.VerifyManifestAsync();
        TestAssert.True(result.Trusted, result.ErrorCode);
        TestAssert.Equal(
            NormalizeHex(fixture.CodeSigner.Thumbprint),
            result.SignerIdentity);
    }

    private static async Task WrongRoot()
    {
        using var fixture = new SyntheticTrust();
        using var other = new SyntheticTrust("Other");
        var context = fixture.CreateContext(
            customRoots: [other.Root]);
        var result = await fixture.VerifyManifestAsync(context: context);
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_CHAIN_UNTRUSTED",
            result.ErrorCode);
    }

    private static async Task MissingIntermediate()
    {
        using var fixture = new SyntheticTrust();
        var context = fixture.CreateContext(extraCertificates: []);
        var result = await fixture.VerifyManifestAsync(context: context);
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_CHAIN_UNTRUSTED",
            result.ErrorCode);
    }

    private static async Task WrongIntermediate()
    {
        using var fixture = new SyntheticTrust();
        using var other = new SyntheticTrust("Other");
        var context = fixture.CreateContext(
            extraCertificates: [other.Intermediate]);
        var result = await fixture.VerifyManifestAsync(context: context);
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_CHAIN_UNTRUSTED",
            result.ErrorCode);
    }

    private static async Task WrongSignerIdentity()
    {
        using var fixture = new SyntheticTrust();
        var wrongSubject = fixture.Policy with
        {
            PublisherSubject = "CN=Unexpected Publisher"
        };
        var subjectContext = fixture.CreateContext(policy: wrongSubject);
        var subjectResult = await fixture.VerifyManifestAsync(
            context: subjectContext,
            installationPolicy: fixture.InstallationPolicy(wrongSubject));
        TestAssert.False(subjectResult.Trusted);
        TestAssert.Equal(
            "INSTALLATION_MANIFEST_SIGNER_REJECTED",
            subjectResult.ErrorCode);

        var wrongThumbprint = fixture.Policy with
        {
            AllowedCertificateThumbprints = [new string('A', 40)]
        };
        var thumbprintContext = fixture.CreateContext(policy: wrongThumbprint);
        var thumbprintResult = await fixture.VerifyManifestAsync(
            context: thumbprintContext,
            installationPolicy: fixture.InstallationPolicy(wrongThumbprint));
        TestAssert.False(thumbprintResult.Trusted);
        TestAssert.Equal(
            "INSTALLATION_MANIFEST_SIGNER_REJECTED",
            thumbprintResult.ErrorCode);
    }

    private static async Task MissingCodeSigningEku()
    {
        using var fixture = new SyntheticTrust();
        using var wrongEku = fixture.CreateLeaf(
            "CN=AgentAccess Production Test",
            "1.3.6.1.5.5.7.3.8",
            3072,
            fixture.Now.AddDays(-2),
            fixture.Now.AddDays(30));
        var policy = fixture.Policy with
        {
            AllowedCertificateThumbprints = [NormalizeHex(wrongEku.Thumbprint)]
        };
        var context = fixture.CreateContext(policy: policy);
        var result = await fixture.VerifyManifestAsync(
            signer: wrongEku,
            context: context,
            installationPolicy: fixture.InstallationPolicy(policy));
        TestAssert.False(result.Trusted);
        TestAssert.Equal("RELEASE_CERTIFICATE_EKU_REJECTED", result.ErrorCode);
    }

    private static async Task WeakKey()
    {
        using var fixture = new SyntheticTrust();
        using var weak = fixture.CreateLeaf(
            "CN=AgentAccess Production Test",
            "1.3.6.1.5.5.7.3.3",
            1024,
            fixture.Now.AddDays(-2),
            fixture.Now.AddDays(30));
        var policy = fixture.Policy with
        {
            AllowedCertificateThumbprints = [NormalizeHex(weak.Thumbprint)]
        };
        var context = fixture.CreateContext(policy: policy);
        var result = await fixture.VerifyManifestAsync(
            signer: weak,
            context: context,
            installationPolicy: fixture.InstallationPolicy(policy));
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_KEY_STRENGTH_REJECTED",
            result.ErrorCode);
    }

    private static async Task InvalidSignerValidity()
    {
        using var fixture = new SyntheticTrust();
        using var expired = fixture.CreateLeaf(
            "CN=AgentAccess Production Test",
            "1.3.6.1.5.5.7.3.3",
            3072,
            fixture.Now.AddDays(-30),
            fixture.Now.AddDays(-1));
        var expiredResult = await VerifyWithSignerAsync(fixture, expired);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_VALIDITY_REJECTED",
            expiredResult.ErrorCode);

        using var future = fixture.CreateLeaf(
            "CN=AgentAccess Production Test",
            "1.3.6.1.5.5.7.3.3",
            3072,
            fixture.Now.AddDays(1),
            fixture.Now.AddDays(30));
        var futureResult = await VerifyWithSignerAsync(fixture, future);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_VALIDITY_REJECTED",
            futureResult.ErrorCode);
    }

    private static async Task AlteredManifestPayload()
    {
        using var fixture = new SyntheticTrust();
        var original = "trusted manifest"u8.ToArray();
        var envelope = fixture.CreateManifestEnvelope(
            original,
            fixture.CodeSigner);
        var verifier = fixture.CreateManifestVerifier();
        var result = await verifier.VerifyAsync(
            "altered manifest"u8.ToArray(),
            envelope,
            fixture.InstallationPolicy(),
            CancellationToken.None);
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "INSTALLATION_MANIFEST_SIGNATURE_INVALID",
            result.ErrorCode);
    }

    private static async Task ManifestTimestampMatrix()
    {
        using var fixture = new SyntheticTrust();
        var data = "canonical manifest"u8.ToArray();
        var verifier = fixture.CreateManifestVerifier();
        var policy = fixture.InstallationPolicy();
        var valid = fixture.CreateManifestEnvelope(data, fixture.CodeSigner);

        foreach (var item in new[]
        {
            (valid with { TimestampTokenBase64 = null }, "RELEASE_TIMESTAMP_MISSING"),
            (valid with { TimestampTokenBase64 = "MDA=" }, "RELEASE_TIMESTAMP_MALFORMED"),
            (fixture.CreateManifestEnvelope(
                data,
                fixture.CodeSigner,
                timestampedValue: "wrong signature"u8.ToArray()),
                "RELEASE_TIMESTAMP_DIGEST_MISMATCH"),
            (fixture.CreateManifestEnvelope(
                data,
                fixture.CodeSigner,
                timestampDigest: HashAlgorithmName.SHA1),
                "RELEASE_TIMESTAMP_DIGEST_ALGORITHM_REJECTED"),
            (fixture.CreateManifestEnvelope(
                data,
                fixture.CodeSigner,
                timestamp: fixture.Now.AddMinutes(10)),
                "RELEASE_TIMESTAMP_FUTURE")
        })
        {
            var result = await verifier.VerifyAsync(
                data,
                item.Item1,
                policy,
                CancellationToken.None);
            TestAssert.False(result.Trusted);
            TestAssert.Equal(item.Item2, result.ErrorCode);
        }

        using var wrongTsa = fixture.CreateLeaf(
            "CN=AgentAccess Wrong Timestamp",
            "1.3.6.1.5.5.7.3.8",
            3072,
            fixture.Now.AddDays(-2),
            fixture.Now.AddDays(30));
        var wrongTsaResult = await verifier.VerifyAsync(
            data,
            fixture.CreateManifestEnvelope(
                data,
                fixture.CodeSigner,
                timestampSigner: wrongTsa),
            policy,
            CancellationToken.None);
        TestAssert.False(wrongTsaResult.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_IDENTITY_REJECTED",
            wrongTsaResult.ErrorCode);

        var agePolicy = fixture.Policy with
        {
            EffectiveAtUtc = fixture.Now.AddDays(-10),
            Timestamp = fixture.Policy.Timestamp with { MaximumAgeDays = 1 }
        };
        var tooOld = await fixture.CreateManifestVerifier(
                fixture.CreateContext(policy: agePolicy))
            .VerifyAsync(
                data,
                fixture.CreateManifestEnvelope(
                    data,
                    fixture.CodeSigner,
                    timestamp: fixture.Now.AddDays(-2)),
                fixture.InstallationPolicy(agePolicy),
                CancellationToken.None);
        TestAssert.False(tooOld.Trusted);
        TestAssert.Equal("RELEASE_TIMESTAMP_TOO_OLD", tooOld.ErrorCode);

        using var other = new SyntheticTrust("UntrustedTimestamp");
        var untrustedPolicy = fixture.Policy with
        {
            Timestamp = fixture.Policy.Timestamp with
            {
                AllowedAuthoritySubjects = [other.TimestampSigner.Subject],
                AllowedAuthorityThumbprints =
                    [NormalizeHex(other.TimestampSigner.Thumbprint)]
            }
        };
        var untrusted = await fixture.CreateManifestVerifier(
                fixture.CreateContext(
                    policy: untrustedPolicy,
                    extraCertificates: [other.Intermediate]))
            .VerifyAsync(
                data,
                fixture.CreateManifestEnvelope(
                    data,
                    fixture.CodeSigner,
                    timestampSigner: other.TimestampSigner),
                fixture.InstallationPolicy(untrustedPolicy),
                CancellationToken.None);
        TestAssert.False(untrusted.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_CHAIN_UNTRUSTED",
            untrusted.ErrorCode);

        var tsaRevocation = fixture.SignRevocation(new SignerRevocationRecord(
            AgentAccessReleaseTrustVersion.Schema,
            1,
            fixture.Authority.AuthorityId,
            fixture.Now,
            [],
            [NormalizeHex(fixture.TimestampSigner.Thumbprint)],
            "KEY_COMPROMISE",
            ManifestSignatureAlgorithm.RsaSha256,
            Convert.ToBase64String(fixture.AuthoritySigner.Export(
                X509ContentType.Cert)),
            "AQ==",
            fixture.Now));
        var revokedState = ReleasePolicyAuthenticator.AcceptRevocation(
            ReleasePolicyAuthenticator.AcceptPolicy(
                null,
                fixture.PolicyEnvelope,
                fixture.Authority,
                fixture.Now),
            tsaRevocation,
            fixture.Authority,
            fixture.Now);
        var revoked = await fixture.CreateManifestVerifier(
                fixture.CreateContext(
                    revocation: tsaRevocation,
                    state: revokedState))
            .VerifyAsync(data, valid, policy, CancellationToken.None);
        TestAssert.False(revoked.Trusted);
        TestAssert.Equal("RELEASE_SIGNER_EMERGENCY_REVOKED", revoked.ErrorCode);

        foreach (var item in new[]
        {
            (WindowsRevocationOutcome.Offline, "RELEASE_REVOCATION_OFFLINE"),
            (WindowsRevocationOutcome.Timeout, "RELEASE_REVOCATION_TIMEOUT"),
            (WindowsRevocationOutcome.Unknown, "RELEASE_REVOCATION_UNKNOWN"),
            (WindowsRevocationOutcome.ResponderError, "RELEASE_REVOCATION_RESPONDER_ERROR")
        })
        {
            var uncertain = await fixture.CreateManifestVerifier(
                    revocationProvider:
                        new StubRevocationStatusProvider(_ => item.Item1))
                .VerifyAsync(data, valid, policy, CancellationToken.None);
            TestAssert.False(uncertain.Trusted);
            TestAssert.Equal(item.Item2, uncertain.ErrorCode);
        }
    }

    private static async Task ManifestTimestampPreservesExpiredSigner()
    {
        using var fixture = new SyntheticTrust();
        using var expired = fixture.CreateLeaf(
            fixture.CodeSigner.Subject,
            "1.3.6.1.5.5.7.3.3",
            3072,
            fixture.Now.AddDays(-30),
            fixture.Now.AddDays(-1));
        var policy = fixture.CreatePolicy(expired, fixture.TimestampSigner) with
        {
            EffectiveAtUtc = fixture.Now.AddDays(-30)
        };
        var context = fixture.CreateContext(policy: policy);
        var data = "expired signer manifest"u8.ToArray();
        var timestamped = fixture.CreateManifestEnvelope(
            data,
            expired,
            timestamp: fixture.Now.AddDays(-2)) with
        {
            SignedAtUtc = fixture.Now.AddYears(5)
        };
        var accepted = await fixture.CreateManifestVerifier(context)
            .VerifyAsync(
                data,
                timestamped,
                fixture.InstallationPolicy(policy),
                CancellationToken.None);
        TestAssert.True(accepted.Trusted, accepted.ErrorCode);
        TestAssert.Equal(
            fixture.Now.AddDays(-2),
            accepted.ReleaseTrust?.TrustedSigningTimeUtc);

        var untimestamped = await fixture.CreateManifestVerifier(context)
            .VerifyAsync(
                data,
                timestamped with { TimestampTokenBase64 = null },
                fixture.InstallationPolicy(policy),
                CancellationToken.None);
        TestAssert.False(untimestamped.Trusted);
        TestAssert.Equal("RELEASE_TIMESTAMP_MISSING", untimestamped.ErrorCode);
    }

    private static async Task ValidTimestamp()
    {
        using var fixture = new SyntheticTrust();
        var cms = fixture.CreateTimestampedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner,
            fixture.TimestampSigner,
            fixture.Now.AddMinutes(-5));
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(cms, fixture.CreateContext());
        TestAssert.True(result.Trusted, result.Code);
        TestAssert.Equal("RELEASE_TIMESTAMP_TRUSTED", result.Code);
    }

    private static async Task MissingTimestamp()
    {
        using var fixture = new SyntheticTrust();
        var cms = fixture.CreateSignedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner);
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(cms, fixture.CreateContext());
        TestAssert.False(result.Trusted);
        TestAssert.Equal("RELEASE_TIMESTAMP_MISSING", result.Code);
    }

    private static async Task MalformedTimestamp()
    {
        using var fixture = new SyntheticTrust();
        var cms = fixture.CreateSignedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner);
        cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(
            new Oid(Rfc3161AttributeOid),
            [0x30, 0x00]));
        var decoded = Decode(cms.Encode());
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(decoded, fixture.CreateContext());
        TestAssert.False(result.Trusted);
        TestAssert.Equal("RELEASE_TIMESTAMP_MALFORMED", result.Code);
    }

    private static async Task WrongTimestampDigest()
    {
        using var fixture = new SyntheticTrust();
        var target = fixture.CreateSignedCms(
            "target"u8.ToArray(),
            fixture.CodeSigner);
        var other = fixture.CreateSignedCms(
            "other"u8.ToArray(),
            fixture.CodeSigner);
        var token = fixture.CreateTimestampToken(
            other.SignerInfos[0],
            fixture.TimestampSigner,
            fixture.Now.AddMinutes(-5));
        target.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(
            new Oid(Rfc3161AttributeOid),
            token));
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(
                Decode(target.Encode()),
                fixture.CreateContext());
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_TIMESTAMP_DIGEST_MISMATCH",
            result.Code);
    }

    private static async Task DisallowedTimestampDigestAlgorithm()
    {
        using var fixture = new SyntheticTrust();
        var cms = fixture.CreateSignedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner);
        var token = fixture.CreateTimestampToken(
            cms.SignerInfos[0],
            fixture.TimestampSigner,
            fixture.Now.AddMinutes(-5),
            HashAlgorithmName.SHA384);
        cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(
            new Oid(Rfc3161AttributeOid),
            token));
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(
                Decode(cms.Encode()),
                fixture.CreateContext());
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_TIMESTAMP_DIGEST_ALGORITHM_REJECTED",
            result.Code);
    }

    private static async Task WrongTimestampSigner()
    {
        using var fixture = new SyntheticTrust();
        using var wrongTsa = fixture.CreateLeaf(
            "CN=Wrong Timestamp Authority",
            "1.3.6.1.5.5.7.3.8",
            3072,
            fixture.Now.AddDays(-2),
            fixture.Now.AddDays(30));
        var cms = fixture.CreateTimestampedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner,
            wrongTsa,
            fixture.Now.AddMinutes(-5));
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(cms, fixture.CreateContext());
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_IDENTITY_REJECTED",
            result.Code);
    }

    private static async Task FutureTimestamp()
    {
        using var fixture = new SyntheticTrust();
        var cms = fixture.CreateTimestampedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner,
            fixture.TimestampSigner,
            fixture.Now.AddHours(1));
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(cms, fixture.CreateContext());
        TestAssert.False(result.Trusted);
        TestAssert.Equal("RELEASE_TIMESTAMP_FUTURE", result.Code);
    }

    private static async Task UntrustedTimestampChain()
    {
        using var fixture = new SyntheticTrust();
        using var other = new SyntheticTrust("Other");
        var cms = fixture.CreateTimestampedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner,
            fixture.TimestampSigner,
            fixture.Now.AddMinutes(-5));
        var result = await fixture.CreateTimestampVerifier()
            .VerifySignedCmsAsync(
                cms,
                fixture.CreateContext(customRoots: [other.Root]));
        TestAssert.False(result.Trusted);
        TestAssert.Equal(
            "RELEASE_CERTIFICATE_CHAIN_UNTRUSTED",
            result.Code);
    }

    private static async Task RevokedCodeSigner()
    {
        using var fixture = new SyntheticTrust();
        var provider = new StubRevocationStatusProvider(certificate =>
            string.Equals(
                NormalizeHex(certificate.Thumbprint),
                NormalizeHex(fixture.CodeSigner.Thumbprint),
                StringComparison.Ordinal)
                ? WindowsRevocationOutcome.Revoked
                : WindowsRevocationOutcome.Good);
        var result = await fixture.VerifyManifestAsync(
            revocationProvider: provider);
        TestAssert.False(result.Trusted);
        TestAssert.Equal("RELEASE_REVOCATION_REVOKED", result.ErrorCode);
    }

    private static async Task RevokedTimestampSigner()
    {
        using var fixture = new SyntheticTrust();
        var provider = new StubRevocationStatusProvider(certificate =>
            string.Equals(
                NormalizeHex(certificate.Thumbprint),
                NormalizeHex(fixture.TimestampSigner.Thumbprint),
                StringComparison.Ordinal)
                ? WindowsRevocationOutcome.Revoked
                : WindowsRevocationOutcome.Good);
        var cms = fixture.CreateTimestampedCms(
            "payload"u8.ToArray(),
            fixture.CodeSigner,
            fixture.TimestampSigner,
            fixture.Now.AddMinutes(-5));
        var verifier = new WindowsTimestampVerifier(
            new WindowsRevocationVerifier(provider));
        var result = await verifier.VerifySignedCmsAsync(
            cms,
            fixture.CreateContext());
        TestAssert.False(result.Trusted);
        TestAssert.Equal("RELEASE_REVOCATION_REVOKED", result.Code);
    }

    private static async Task RevocationMatrix()
    {
        using var fixture = new SyntheticTrust();
        foreach (var item in new[]
        {
            (WindowsRevocationOutcome.Offline, "RELEASE_REVOCATION_OFFLINE"),
            (WindowsRevocationOutcome.Timeout, "RELEASE_REVOCATION_TIMEOUT"),
            (WindowsRevocationOutcome.Unknown, "RELEASE_REVOCATION_UNKNOWN"),
            (WindowsRevocationOutcome.ResponderError, "RELEASE_REVOCATION_RESPONDER_ERROR")
        })
        {
            var verifier = new WindowsRevocationVerifier(
                new StubRevocationStatusProvider(_ => item.Item1));
            var context = fixture.CreateContext(
                cache: new MemoryWindowsRevocationCache());
            var result = await verifier.VerifyAsync(
                fixture.CodeSigner,
                context,
                "1.3.6.1.5.5.7.3.3");
            TestAssert.False(result.Trusted);
            TestAssert.Equal(item.Item2, result.Code);
        }

        var goodCache = new MemoryWindowsRevocationCache();
        var goodContext = fixture.CreateContext(cache: goodCache);
        var good = await new WindowsRevocationVerifier(
            new StubRevocationStatusProvider(_ => WindowsRevocationOutcome.Good))
            .VerifyAsync(
                fixture.CodeSigner,
                goodContext,
                "1.3.6.1.5.5.7.3.3");
        TestAssert.True(good.Trusted);
        TestAssert.True(goodCache.Read(fixture.CodeSigner.Thumbprint) is null);

        foreach (var checkedAt in new[]
        {
            fixture.Now,
            fixture.Now.AddHours(1),
            fixture.Now.AddHours(-48)
        })
        {
            var cache = new MemoryWindowsRevocationCache();
            cache.Write(new WindowsRevocationCacheEntry(
                fixture.CodeSigner.Thumbprint,
                checkedAt));
            var rejected = await new WindowsRevocationVerifier(
                new StubRevocationStatusProvider(_ =>
                    WindowsRevocationOutcome.Offline))
                .VerifyAsync(
                    fixture.CodeSigner,
                    fixture.CreateContext(cache: cache),
                    "1.3.6.1.5.5.7.3.3");
            TestAssert.False(rejected.Trusted);
            TestAssert.Equal("RELEASE_REVOCATION_OFFLINE", rejected.Code);
        }
    }

    private static async Task RevocationCancellation()
    {
        using var fixture = new SyntheticTrust();
        using var source = new CancellationTokenSource();
        source.Cancel();
        try
        {
            await new WindowsRevocationVerifier(
                new StubRevocationStatusProvider(_ =>
                    WindowsRevocationOutcome.Good))
                .VerifyAsync(
                    fixture.CodeSigner,
                    fixture.CreateContext(),
                    "1.3.6.1.5.5.7.3.3",
                    cancellationToken: source.Token);
            throw new InvalidOperationException("Cancellation was ignored.");
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static Task PolicyAuthenticationFailures()
    {
        using var fixture = new SyntheticTrust();
        var invalid = fixture.PolicyEnvelope with
        {
            SignatureBase64 = Convert.ToBase64String([1, 2, 3])
        };
        var invalidDecision = ReleasePolicyAuthenticator
            .VerifyPolicySignature(invalid, fixture.Authority);
        TestAssert.False(invalidDecision.Trusted);
        TestAssert.Equal(
            "RELEASE_POLICY_SIGNATURE_INVALID",
            invalidDecision.Code);

        var wrongAuthority = fixture.PolicyEnvelope with
        {
            AuthorityId = "wrong-authority"
        };
        var wrongDecision = ReleasePolicyAuthenticator
            .VerifyPolicySignature(wrongAuthority, fixture.Authority);
        TestAssert.False(wrongDecision.Trusted);
        TestAssert.Equal(
            "RELEASE_POLICY_AUTHORITY_REJECTED",
            wrongDecision.Code);
        return Task.CompletedTask;
    }

    private static Task PersistentTrustLifecycle()
    {
        using var fixture = new SyntheticTrust();
        using var temporary = new TemporaryDirectory();
        var stateRoot = Path.Combine(temporary.Path, "state");
        var root = Path.Combine(stateRoot, "release-trust");
        var store = new JsonReleaseTrustStore(root);
        var initialized = store.Initialize(
            fixture.Authority,
            fixture.PolicyEnvelope,
            revocation: null,
            fixture.Now);
        TestAssert.Equal(1, initialized.State.ActivePolicyGeneration);
        TestAssert.Equal(0L, initialized.State.HighestRevocationRevision);

        var restarted = new JsonReleaseTrustStore(root).ReadRequired();
        TestAssert.Equal(
            fixture.Policy.PolicyId,
            restarted.State.ActivePolicyId);
        var policyPath = Path.Combine(temporary.Path, "signer-policy.json");
        File.WriteAllText(
            policyPath,
            JsonSerializer.Serialize(
                fixture.InstallationPolicy(),
                InstallationJson.CreateOptions(writeIndented: true)));
        var services = WindowsReleaseTrustProvider
            .CreatePackageServicesFromDirectory(
                policyPath,
                InstallationLayout.Create(
                    Path.Combine(temporary.Path, "product"),
                    stateRoot));
        TestAssert.Equal(SigningProfile.Production, services.Policy.Profile);
        var generationOnePointer = File.ReadAllBytes(Path.Combine(
            root,
            "current.json"));

        var generationTwo = fixture.Policy with
        {
            PolicyId = "agentaccess-production-2",
            Generation = 2,
            PreviousPolicyIds = [fixture.Policy.PolicyId]
        };
        var envelopeTwo = fixture.SignPolicy(generationTwo);
        var rotated = store.AcceptPolicy(
            fixture.Authority,
            envelopeTwo,
            fixture.Now);
        TestAssert.Equal(2, rotated.State.ActivePolicyGeneration);
        TestAssert.True(rotated.State.AcceptedPolicyIds.Contains(
            fixture.Policy.PolicyId,
            StringComparer.Ordinal));
        var generationTwoPointer = File.ReadAllBytes(Path.Combine(
            root,
            "current.json"));
        File.WriteAllBytes(
            Path.Combine(root, "current.json"),
            generationOnePointer);
        TestAssert.Code(
            "RELEASE_TRUST_STATE_ROLLBACK",
            () => new JsonReleaseTrustStore(root).ReadRequired());
        File.WriteAllBytes(
            Path.Combine(root, "current.json"),
            generationTwoPointer);
        TestAssert.Code(
            "RELEASE_POLICY_DUPLICATE",
            () => store.AcceptPolicy(
                fixture.Authority,
                envelopeTwo,
                fixture.Now));

        var revocation = fixture.SignRevocation(new SignerRevocationRecord(
            AgentAccessReleaseTrustVersion.Schema,
            1,
            fixture.Authority.AuthorityId,
            fixture.Now,
            [fixture.Policy.PolicyId],
            [],
            "KEY_COMPROMISE",
            ManifestSignatureAlgorithm.RsaSha256,
            Convert.ToBase64String(fixture.AuthoritySigner.Export(
                X509ContentType.Cert)),
            "AQ==",
            fixture.Now));
        var revoked = store.AcceptRevocation(
            fixture.Authority,
            revocation,
            fixture.Now);
        TestAssert.Equal(1L, revoked.State.HighestRevocationRevision);
        TestAssert.Equal(
            1L,
            new JsonReleaseTrustStore(root).ReadRequired()
                .Revocation?.Revision);

        using var other = new SyntheticTrust("WrongStoreAuthority");
        TestAssert.Code(
            "RELEASE_POLICY_AUTHORITY_REJECTED",
            () => store.AcceptPolicy(
                other.Authority,
                other.PolicyEnvelope,
                fixture.Now));
        return Task.CompletedTask;
    }

    private static Task PersistentTrustDeletionAndRollback()
    {
        using var fixture = new SyntheticTrust();

        using (var missing = new TemporaryDirectory())
        {
            var root = Path.Combine(missing.Path, "release-trust");
            var store = new JsonReleaseTrustStore(root);
            store.Initialize(
                fixture.Authority,
                fixture.PolicyEnvelope,
                null,
                fixture.Now);
            File.Delete(Path.Combine(
                CurrentSnapshotDirectory(root),
                JsonReleaseTrustStore.StateFileName));
            TestAssert.Code(
                "RELEASE_TRUST_STATE_MISSING",
                () => new JsonReleaseTrustStore(root).ReadRequired());
        }

        using (var missingRecord = new TemporaryDirectory())
        {
            var root = Path.Combine(missingRecord.Path, "release-trust");
            var store = new JsonReleaseTrustStore(root);
            store.Initialize(
                fixture.Authority,
                fixture.PolicyEnvelope,
                null,
                fixture.Now);
            var revocation = CreateRevocation(fixture, revision: 1);
            store.AcceptRevocation(fixture.Authority, revocation, fixture.Now);
            File.Delete(Path.Combine(
                CurrentSnapshotDirectory(root),
                JsonReleaseTrustStore.RevocationFileName));
            TestAssert.Code(
                "RELEASE_REVOCATION_RECORD_REQUIRED",
                () => new JsonReleaseTrustStore(root).ReadRequired());
        }

        using (var rollback = new TemporaryDirectory())
        {
            var root = Path.Combine(rollback.Path, "release-trust");
            var store = new JsonReleaseTrustStore(root);
            store.Initialize(
                fixture.Authority,
                fixture.PolicyEnvelope,
                null,
                fixture.Now);
            var generationTwo = fixture.Policy with
            {
                PolicyId = "agentaccess-production-2",
                Generation = 2,
                PreviousPolicyIds = [fixture.Policy.PolicyId]
            };
            store.AcceptPolicy(
                fixture.Authority,
                fixture.SignPolicy(generationTwo),
                fixture.Now);
            var statePath = Path.Combine(
                CurrentSnapshotDirectory(root),
                JsonReleaseTrustStore.StateFileName);
            var state = InstallationJson.Deserialize<ReleaseTrustState>(
                File.ReadAllBytes(statePath));
            File.WriteAllText(
                statePath,
                JsonSerializer.Serialize(
                    state with { ActivePolicyGeneration = 1 },
                    InstallationJson.CreateOptions(writeIndented: true)));
            TestAssert.Code(
                "RELEASE_TRUST_STATE_ROLLBACK",
                () => new JsonReleaseTrustStore(root).ReadRequired());
        }

        using (var mismatch = new TemporaryDirectory())
        {
            var root = Path.Combine(mismatch.Path, "release-trust");
            var store = new JsonReleaseTrustStore(root);
            store.Initialize(
                fixture.Authority,
                fixture.PolicyEnvelope,
                null,
                fixture.Now);
            store.AcceptRevocation(
                fixture.Authority,
                CreateRevocation(fixture, revision: 1),
                fixture.Now);
            var recordPath = Path.Combine(
                CurrentSnapshotDirectory(root),
                JsonReleaseTrustStore.RevocationFileName);
            File.WriteAllText(
                recordPath,
                JsonSerializer.Serialize(
                    CreateRevocation(fixture, revision: 2),
                    InstallationJson.CreateOptions(writeIndented: true)));
            TestAssert.Code(
                "RELEASE_REVOCATION_STATE_MISMATCH",
                () => new JsonReleaseTrustStore(root).ReadRequired());
        }
        return Task.CompletedTask;
    }

    private static Task PersistentTrustInterruptedTransaction()
    {
        using var fixture = new SyntheticTrust();
        using var temporary = new TemporaryDirectory();
        var root = Path.Combine(temporary.Path, "release-trust");
        Directory.CreateDirectory(Path.Combine(
            root,
            "snapshots",
            ".staging-interrupted"));
        File.WriteAllText(
            Path.Combine(root, "snapshots", ".staging-interrupted", "partial"),
            "partial");
        var store = new JsonReleaseTrustStore(root);
        var snapshot = store.Initialize(
            fixture.Authority,
            fixture.PolicyEnvelope,
            null,
            fixture.Now);
        TestAssert.Equal(
            fixture.Policy.PolicyId,
            snapshot.State.ActivePolicyId);
        TestAssert.Equal(
            fixture.Policy.PolicyId,
            new JsonReleaseTrustStore(root).ReadRequired()
                .State.ActivePolicyId);
        return Task.CompletedTask;
    }

    private static SignerRevocationRecord CreateRevocation(
        SyntheticTrust fixture,
        long revision) =>
        fixture.SignRevocation(new SignerRevocationRecord(
            AgentAccessReleaseTrustVersion.Schema,
            revision,
            fixture.Authority.AuthorityId,
            fixture.Now,
            ["historical-policy"],
            [],
            "KEY_COMPROMISE",
            ManifestSignatureAlgorithm.RsaSha256,
            Convert.ToBase64String(fixture.AuthoritySigner.Export(
                X509ContentType.Cert)),
            "AQ==",
            fixture.Now));

    private static string CurrentSnapshotDirectory(string root)
    {
        using var pointer = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(root, "current.json")));
        var snapshotId = pointer.RootElement
            .GetProperty("snapshotId")
            .GetString()
            ?? throw new InvalidOperationException(
                "The trust pointer omitted its snapshot identifier.");
        return Path.Combine(root, "snapshots", snapshotId);
    }

    private static async Task PolicyRotation()
    {
        using var fixture = new SyntheticTrust();
        using var replacement = fixture.CreateLeaf(
            fixture.CodeSigner.Subject,
            "1.3.6.1.5.5.7.3.3",
            3072,
            fixture.Now.AddDays(-2),
            fixture.Now.AddDays(30));
        var state = ReleasePolicyAuthenticator.AcceptPolicy(
            null,
            fixture.PolicyEnvelope,
            fixture.Authority,
            fixture.Now);
        var generationTwo = fixture.Policy with
        {
            PolicyId = "agentaccess-production-2",
            Generation = 2,
            AllowedCertificateThumbprints =
            [
                NormalizeHex(fixture.CodeSigner.Thumbprint),
                NormalizeHex(replacement.Thumbprint)
            ],
            PreviousPolicyIds = [fixture.Policy.PolicyId],
            RetiresAtUtc = fixture.Now.AddDays(7)
        };
        var envelopeTwo = fixture.SignPolicy(generationTwo);
        var rotated = ReleasePolicyAuthenticator.AcceptPolicy(
            state,
            envelopeTwo,
            fixture.Authority,
            fixture.Now);
        TestAssert.Equal(2, rotated.ActivePolicyGeneration);
        TestAssert.Code(
            "RELEASE_POLICY_DUPLICATE",
            () => ReleasePolicyAuthenticator.AcceptPolicy(
                rotated,
                envelopeTwo,
                fixture.Authority,
                fixture.Now));
        TestAssert.Code(
            "RELEASE_POLICY_GENERATION_ROLLBACK",
            () => ReleasePolicyAuthenticator.AcceptPolicy(
                rotated,
                fixture.PolicyEnvelope,
                fixture.Authority,
                fixture.Now));

        var overlapContext = fixture.CreateContext(
            policy: generationTwo,
            state: rotated);
        var overlapPolicy = fixture.InstallationPolicy(generationTwo);
        var oldSigner = await fixture.VerifyManifestAsync(
            signer: fixture.CodeSigner,
            context: overlapContext,
            installationPolicy: overlapPolicy);
        var newSigner = await fixture.VerifyManifestAsync(
            signer: replacement,
            context: overlapContext,
            installationPolicy: overlapPolicy);
        TestAssert.True(oldSigner.Trusted, oldSigner.ErrorCode);
        TestAssert.True(newSigner.Trusted, newSigner.ErrorCode);

        var retiredEnvelope = fixture.SignPolicy(generationTwo with
        {
            RetiresAtUtc = fixture.Now.AddMinutes(-1)
        });
        var retired = ReleasePolicyAuthenticator.EvaluateActivePolicy(
            rotated,
            retiredEnvelope,
            fixture.Authority,
            "0.7.0-dev",
            fixture.Now);
        TestAssert.False(retired.Trusted);
        TestAssert.Equal("RELEASE_POLICY_RETIRED", retired.Code);

        var generationThree = generationTwo with
        {
            PolicyId = "agentaccess-production-3",
            Generation = 3,
            AllowedCertificateThumbprints =
                [NormalizeHex(replacement.Thumbprint)],
            PreviousPolicyIds = [generationTwo.PolicyId],
            RetiresAtUtc = null
        };
        var envelopeThree = fixture.SignPolicy(generationThree);
        var completed = ReleasePolicyAuthenticator.AcceptPolicy(
            rotated,
            envelopeThree,
            fixture.Authority,
            fixture.Now);
        var completedContext = fixture.CreateContext(
            policy: generationThree,
            state: completed);
        var completedPolicy = fixture.InstallationPolicy(generationThree);
        var retiredSigner = await fixture.VerifyManifestAsync(
            signer: fixture.CodeSigner,
            context: completedContext,
            installationPolicy: completedPolicy);
        var activeSigner = await fixture.VerifyManifestAsync(
            signer: replacement,
            context: completedContext,
            installationPolicy: completedPolicy);
        TestAssert.False(retiredSigner.Trusted);
        TestAssert.Equal(
            "INSTALLATION_MANIFEST_SIGNER_REJECTED",
            retiredSigner.ErrorCode);
        TestAssert.True(activeSigner.Trusted, activeSigner.ErrorCode);
    }

    private static Task EmergencyRevocation()
    {
        using var fixture = new SyntheticTrust();
        var state = ReleasePolicyAuthenticator.AcceptPolicy(
            null,
            fixture.PolicyEnvelope,
            fixture.Authority,
            fixture.Now);
        var record = fixture.SignRevocation(new SignerRevocationRecord(
            AgentAccessReleaseTrustVersion.Schema,
            1,
            fixture.Authority.AuthorityId,
            fixture.Now,
            [fixture.Policy.PolicyId],
            [],
            "KEY_COMPROMISE",
            ManifestSignatureAlgorithm.RsaSha256,
            Convert.ToBase64String(fixture.AuthoritySigner.Export(
                X509ContentType.Cert)),
            "AQ==",
            fixture.Now));
        var updated = ReleasePolicyAuthenticator.AcceptRevocation(
            state,
            record,
            fixture.Authority,
            fixture.Now);
        var decision = ReleasePolicyAuthenticator
            .EvaluateEmergencyRevocation(
                updated,
                record,
                fixture.Authority,
                fixture.Policy.PolicyId,
                fixture.CodeSigner.Thumbprint,
                fixture.Now);
        TestAssert.False(decision.Trusted);
        TestAssert.Equal(
            "RELEASE_SIGNER_EMERGENCY_REVOKED",
            decision.Code);
        TestAssert.Code(
            "RELEASE_REVOCATION_DUPLICATE",
            () => ReleasePolicyAuthenticator.AcceptRevocation(
                updated,
                record,
                fixture.Authority,
                fixture.Now));
        var stale = fixture.SignRevocation(record with { Revision = 1 });
        var newerState = updated with { HighestRevocationRevision = 2 };
        TestAssert.Code(
            "RELEASE_REVOCATION_REVISION_ROLLBACK",
            () => ReleasePolicyAuthenticator.AcceptRevocation(
                newerState,
                stale,
                fixture.Authority,
                fixture.Now));

        var certificateRecord = fixture.SignRevocation(record with
        {
            Revision = 2,
            RevokedPolicyIds = [],
            RevokedCertificateThumbprints =
                [NormalizeHex(fixture.CodeSigner.Thumbprint)]
        });
        var certificateUpdated = ReleasePolicyAuthenticator.AcceptRevocation(
            updated,
            certificateRecord,
            fixture.Authority,
            fixture.Now);
        var certificateDecision = ReleasePolicyAuthenticator
            .EvaluateEmergencyRevocation(
                certificateUpdated,
                certificateRecord,
                fixture.Authority,
                fixture.Policy.PolicyId,
                fixture.CodeSigner.Thumbprint,
                fixture.Now);
        TestAssert.False(certificateDecision.Trusted);
        TestAssert.Equal(
            "RELEASE_SIGNER_EMERGENCY_REVOKED",
            certificateDecision.Code);

        var wrongAuthority = certificateRecord with
        {
            Revision = 3,
            AuthorityId = "wrong-authority"
        };
        TestAssert.Code(
            "RELEASE_REVOCATION_AUTHORITY_REJECTED",
            () => ReleasePolicyAuthenticator.AcceptRevocation(
                certificateUpdated,
                wrongAuthority,
                fixture.Authority,
                fixture.Now));
        var unsigned = certificateRecord with
        {
            Revision = 3,
            SignatureBase64 = Convert.ToBase64String([1])
        };
        TestAssert.Code(
            "RELEASE_REVOCATION_SIGNATURE_INVALID",
            () => ReleasePolicyAuthenticator.AcceptRevocation(
                certificateUpdated,
                unsigned,
                fixture.Authority,
                fixture.Now));
        var malformed = certificateRecord with { Revision = 0 };
        TestAssert.Code(
            "RELEASE_SIGNER_REVOCATION_INVALID",
            () => ReleasePolicyAuthenticator.AcceptRevocation(
                certificateUpdated,
                malformed,
                fixture.Authority,
                fixture.Now));
        return Task.CompletedTask;
    }

    private static async Task<ManifestSignatureResult> VerifyWithSignerAsync(
        SyntheticTrust fixture,
        X509Certificate2 signer)
    {
        var policy = fixture.Policy with
        {
            AllowedCertificateThumbprints = [NormalizeHex(signer.Thumbprint)]
        };
        return await fixture.VerifyManifestAsync(
            signer: signer,
            context: fixture.CreateContext(policy: policy),
            installationPolicy: fixture.InstallationPolicy(policy));
    }

    private static SignedCms Decode(byte[] encoded)
    {
        var decoded = new SignedCms();
        decoded.Decode(encoded);
        return decoded;
    }

    private static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

    private sealed class StubRevocationStatusProvider(
        Func<X509Certificate2, WindowsRevocationOutcome> selector) :
        IWindowsRevocationStatusProvider
    {
        public Task<WindowsRevocationOutcome> CheckAsync(
            X509Certificate2 certificate,
            X509Certificate2Collection extraCertificates,
            X509Certificate2Collection customTrustRoots,
            string requiredEnhancedKeyUsageOid,
            DateTimeOffset verificationTimeUtc,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(selector(certificate));
        }
    }

    private sealed class SyntheticTrust : IDisposable
    {
        private readonly string _suffix;

        public SyntheticTrust(string suffix = "Primary")
        {
            _suffix = suffix;
            Now = DateTimeOffset.Parse("2026-08-27T12:00:00Z");
            Root = CreateRoot(
                $"CN=AgentAccess Test Root {suffix}",
                Now.AddYears(-1),
                Now.AddYears(5));
            Intermediate = CreateIssuedCertificate(
                $"CN=AgentAccess Test Intermediate {suffix}",
                Root,
                3072,
                Now.AddMonths(-6),
                Now.AddYears(2),
                enhancedKeyUsageOid: null,
                certificateAuthority: true);
            CodeSigner = CreateLeaf(
                "CN=AgentAccess Production Test",
                "1.3.6.1.5.5.7.3.3",
                3072,
                Now.AddDays(-2),
                Now.AddDays(30));
            TimestampSigner = CreateLeaf(
                "CN=AgentAccess Timestamp Test",
                "1.3.6.1.5.5.7.3.8",
                3072,
                Now.AddDays(-2),
                Now.AddDays(30));
            AuthoritySigner = CreateSelfSignedSigner(
                "CN=AgentAccess Release Authority Test",
                3072,
                Now.AddYears(-1),
                Now.AddYears(5));
            Policy = CreatePolicy(CodeSigner, TimestampSigner);
            Authority = new ReleasePolicyAuthority(
                AgentAccessReleaseTrustVersion.Schema,
                "agentaccess-release-authority",
                AuthoritySigner.Subject,
                [NormalizeHex(AuthoritySigner.Thumbprint)],
                ["rsa-sha256"],
                2048,
                1,
                0);
            PolicyEnvelope = SignPolicy(Policy);
        }

        public DateTimeOffset Now { get; }
        public X509Certificate2 Root { get; }
        public X509Certificate2 Intermediate { get; }
        public X509Certificate2 CodeSigner { get; }
        public X509Certificate2 TimestampSigner { get; }
        public X509Certificate2 AuthoritySigner { get; }
        public ProductionSignerPolicy Policy { get; }
        public ReleasePolicyAuthority Authority { get; }
        public AuthenticatedProductionSignerPolicy PolicyEnvelope { get; }

        public X509Certificate2 CreateLeaf(
            string subject,
            string enhancedKeyUsageOid,
            int keySize,
            DateTimeOffset notBefore,
            DateTimeOffset notAfter) =>
            CreateIssuedCertificate(
                subject,
                Intermediate,
                keySize,
                notBefore,
                notAfter,
                enhancedKeyUsageOid,
                certificateAuthority: false);

        public ProductionSignerPolicy CreatePolicy(
            X509Certificate2 codeSigner,
            X509Certificate2 timestampSigner) =>
            new(
                AgentAccessReleaseTrustVersion.Schema,
                "agentaccess-production-1",
                1,
                codeSigner.Subject,
                [NormalizeHex(codeSigner.Thumbprint)],
                ["1.3.6.1.5.5.7.3.3"],
                ["rsa"],
                ["sha256"],
                2048,
                new TimestampPolicy(
                    true,
                    [timestampSigner.Subject],
                    [NormalizeHex(timestampSigner.Thumbprint)],
                    300,
                    3650),
                new RevocationPolicy(
                    true,
                    2,
                    false,
                    0,
                    RevocationNetworkFailureBehavior.FailClosed),
                Now.AddDays(-1),
                null,
                [],
                "0.7.0-dev");

        public SignerPolicy InstallationPolicy(
            ProductionSignerPolicy? productionPolicy = null)
        {
            var selected = productionPolicy ?? Policy;
            return new SignerPolicy(
                AgentAccessInstallationVersion.ManifestSchema,
                selected.PolicyId,
                SigningProfile.Production,
                selected.PublisherSubject,
                selected.AllowedCertificateThumbprints,
                ["rsa-sha256"],
                [PackageFileRole.Setup],
                true,
                true,
                selected.MinimumProductVersion);
        }

        public AuthenticatedProductionSignerPolicy SignPolicy(
            ProductionSignerPolicy policy)
        {
            var unsigned = new AuthenticatedProductionSignerPolicy(
                AgentAccessReleaseTrustVersion.Schema,
                Authority.AuthorityId,
                policy,
                ManifestSignatureAlgorithm.RsaSha256,
                Convert.ToBase64String(AuthoritySigner.Export(
                    X509ContentType.Cert)),
                "AQ==",
                Now);
            using var rsa = AuthoritySigner.GetRSAPrivateKey()
                ?? throw new InvalidOperationException(
                    "Authority private key is unavailable.");
            var signature = rsa.SignData(
                ReleaseTrustCanonicalizer
                    .CanonicalizePolicyEnvelopePayload(unsigned),
                Sha256,
                RSASignaturePadding.Pkcs1);
            return unsigned with
            {
                SignatureBase64 = Convert.ToBase64String(signature)
            };
        }

        public SignerRevocationRecord SignRevocation(
            SignerRevocationRecord record)
        {
            using var rsa = AuthoritySigner.GetRSAPrivateKey()
                ?? throw new InvalidOperationException(
                    "Authority private key is unavailable.");
            var signature = rsa.SignData(
                ReleaseTrustCanonicalizer
                    .CanonicalizeRevocationPayload(record),
                Sha256,
                RSASignaturePadding.Pkcs1);
            return record with
            {
                SignatureBase64 = Convert.ToBase64String(signature)
            };
        }

        public WindowsProductionTrustContext CreateContext(
            ProductionSignerPolicy? policy = null,
            IReadOnlyList<X509Certificate2>? customRoots = null,
            IReadOnlyList<X509Certificate2>? extraCertificates = null,
            SignerRevocationRecord? revocation = null,
            ReleaseTrustState? state = null,
            IWindowsRevocationCache? cache = null)
        {
            var selectedPolicy = policy ?? Policy;
            var envelope = ReferenceEquals(selectedPolicy, Policy)
                ? PolicyEnvelope
                : SignPolicy(selectedPolicy);
            var selectedState = state ?? new ReleaseTrustState(
                AgentAccessReleaseTrustVersion.Schema,
                selectedPolicy.PolicyId,
                selectedPolicy.Generation,
                [selectedPolicy.PolicyId],
                revocation?.Revision ?? 0,
                Now);
            var roots = new X509Certificate2Collection();
            roots.AddRange((customRoots ?? [Root]).ToArray());
            var extra = new X509Certificate2Collection();
            extra.AddRange((extraCertificates ?? [Intermediate]).ToArray());
            return new WindowsProductionTrustContext(
                envelope,
                Authority,
                selectedState,
                revocation,
                roots,
                extra,
                cache ?? new MemoryWindowsRevocationCache(),
                () => Now);
        }

        public WindowsManifestSignatureVerifier CreateManifestVerifier(
            WindowsProductionTrustContext? context = null,
            IWindowsRevocationStatusProvider? revocationProvider = null) =>
            new(
                context ?? CreateContext(),
                new WindowsRevocationVerifier(
                    revocationProvider
                        ?? new StubRevocationStatusProvider(_ =>
                            WindowsRevocationOutcome.Good)));

        public WindowsTimestampVerifier CreateTimestampVerifier(
            IWindowsRevocationStatusProvider? revocationProvider = null) =>
            new(new WindowsRevocationVerifier(
                revocationProvider
                    ?? new StubRevocationStatusProvider(_ =>
                        WindowsRevocationOutcome.Good)));

        public async Task<ManifestSignatureResult> VerifyManifestAsync(
            X509Certificate2? signer = null,
            WindowsProductionTrustContext? context = null,
            SignerPolicy? installationPolicy = null,
            IWindowsRevocationStatusProvider? revocationProvider = null)
        {
            var data = "canonical manifest"u8.ToArray();
            var selectedSigner = signer ?? CodeSigner;
            var selectedContext = context ?? CreateContext();
            return await CreateManifestVerifier(
                    selectedContext,
                    revocationProvider)
                .VerifyAsync(
                    data,
                    CreateManifestEnvelope(data, selectedSigner),
                    installationPolicy ?? InstallationPolicy(
                        selectedContext.Policy),
                    CancellationToken.None);
        }

        public ManifestSignatureEnvelope CreateManifestEnvelope(
            byte[] data,
            X509Certificate2 signer,
            X509Certificate2? timestampSigner = null,
            DateTimeOffset? timestamp = null,
            HashAlgorithmName? timestampDigest = null,
            byte[]? timestampedValue = null)
        {
            using var rsa = signer.GetRSAPrivateKey()
                ?? throw new InvalidOperationException(
                    "Signer private key is unavailable.");
            var rawSignature = rsa.SignData(
                data,
                Sha256,
                RSASignaturePadding.Pkcs1);
            var token = CreateTimestampTokenForData(
                timestampedValue ?? rawSignature,
                timestampSigner ?? TimestampSigner,
                timestamp ?? Now.AddMinutes(-10),
                timestampDigest ?? Sha256);
            return new ManifestSignatureEnvelope(
                AgentAccessInstallationVersion.SignatureSchema,
                Policy.PolicyId,
                Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
                ManifestSignatureAlgorithm.RsaSha256,
                Convert.ToBase64String(signer.Export(X509ContentType.Cert)),
                Convert.ToBase64String(rawSignature),
                Now.AddMinutes(-10),
                Convert.ToBase64String(token));
        }

        public SignedCms CreateSignedCms(
            byte[] content,
            X509Certificate2 signer)
        {
            var cms = new SignedCms(new ContentInfo(content));
            var cmsSigner = new CmsSigner(
                SubjectIdentifierType.IssuerAndSerialNumber,
                signer)
            {
                DigestAlgorithm = new Oid(
                    "2.16.840.1.101.3.4.2.1"),
                IncludeOption = X509IncludeOption.EndCertOnly,
                SignaturePadding = RSASignaturePadding.Pkcs1
            };
            cmsSigner.Certificates.Add(Intermediate);
            cmsSigner.Certificates.Add(Root);
            cms.ComputeSignature(cmsSigner);
            return cms;
        }

        public SignedCms CreateTimestampedCms(
            byte[] content,
            X509Certificate2 codeSigner,
            X509Certificate2 timestampSigner,
            DateTimeOffset timestamp)
        {
            var cms = CreateSignedCms(content, codeSigner);
            var token = CreateTimestampToken(
                cms.SignerInfos[0],
                timestampSigner,
                timestamp);
            cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(
                new Oid(Rfc3161AttributeOid),
                token));
            return Decode(cms.Encode());
        }

        public byte[] CreateTimestampToken(
            SignerInfo signerInfo,
            X509Certificate2 timestampSigner,
            DateTimeOffset timestamp,
            HashAlgorithmName? imprintAlgorithm = null)
        {
            var request = Rfc3161TimestampRequest.CreateFromSignerInfo(
                signerInfo,
                imprintAlgorithm ?? Sha256,
                new Oid(TimestampPolicyOid),
                nonce: null,
                requestSignerCertificates: true,
                extensions: null);
            return CreateTimestampToken(request, timestampSigner, timestamp);
        }

        public byte[] CreateTimestampTokenForData(
            byte[] data,
            X509Certificate2 timestampSigner,
            DateTimeOffset timestamp,
            HashAlgorithmName imprintAlgorithm)
        {
            var request = Rfc3161TimestampRequest.CreateFromData(
                data,
                imprintAlgorithm,
                new Oid(TimestampPolicyOid),
                nonce: null,
                requestSignerCertificates: true,
                extensions: null);
            return CreateTimestampToken(request, timestampSigner, timestamp);
        }

        private byte[] CreateTimestampToken(
            Rfc3161TimestampRequest request,
            X509Certificate2 timestampSigner,
            DateTimeOffset timestamp)
        {
            var tstInfo = BuildTstInfo(request, timestamp);
            var tokenCms = new SignedCms(new ContentInfo(
                new Oid(TstInfoOid),
                tstInfo));
            var signer = new CmsSigner(
                SubjectIdentifierType.IssuerAndSerialNumber,
                timestampSigner)
            {
                DigestAlgorithm = new Oid(
                    "2.16.840.1.101.3.4.2.1"),
                IncludeOption = X509IncludeOption.EndCertOnly,
                SignaturePadding = RSASignaturePadding.Pkcs1
            };
            signer.Certificates.Add(Intermediate);
            signer.Certificates.Add(Root);
            var values = new AsnEncodedDataCollection
            {
                new AsnEncodedData(
                    new Oid(SigningCertificateV2Oid),
                    BuildSigningCertificateV2(timestampSigner))
            };
            signer.SignedAttributes.Add(new CryptographicAttributeObject(
                new Oid(SigningCertificateV2Oid),
                values));
            tokenCms.ComputeSignature(signer);
            return tokenCms.Encode();
        }

        public void Dispose()
        {
            AuthoritySigner.Dispose();
            TimestampSigner.Dispose();
            CodeSigner.Dispose();
            Intermediate.Dispose();
            Root.Dispose();
        }

        private static byte[] BuildTstInfo(
            Rfc3161TimestampRequest request,
            DateTimeOffset timestamp)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            writer.PushSequence();
            writer.WriteInteger(1);
            writer.WriteObjectIdentifier(
                request.RequestedPolicyId?.Value ?? TimestampPolicyOid);
            writer.PushSequence();
            writer.PushSequence();
            writer.WriteObjectIdentifier(
                request.HashAlgorithmId.Value
                    ?? "2.16.840.1.101.3.4.2.1");
            writer.WriteNull();
            writer.PopSequence();
            writer.WriteOctetString(request.GetMessageHash().Span);
            writer.PopSequence();
            writer.WriteInteger(1);
            writer.WriteGeneralizedTime(
                timestamp,
                omitFractionalSeconds: true);
            writer.PopSequence();
            return writer.Encode();
        }

        private static byte[] BuildSigningCertificateV2(
            X509Certificate2 certificate)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            writer.PushSequence();
            writer.PushSequence();
            writer.PushSequence();
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
            writer.PopSequence();
            writer.PopSequence();
            writer.PopSequence();
            return writer.Encode();
        }

        private static X509Certificate2 CreateRoot(
            string subject,
            DateTimeOffset notBefore,
            DateTimeOffset notAfter)
        {
            using var rsa = RSA.Create(3072);
            var request = new CertificateRequest(
                subject,
                rsa,
                Sha256,
                RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.KeyCertSign
                        | X509KeyUsageFlags.CrlSign
                        | X509KeyUsageFlags.DigitalSignature,
                    true));
            request.CertificateExtensions.Add(
                new X509SubjectKeyIdentifierExtension(
                    request.PublicKey,
                    false));
            return request.CreateSelfSigned(notBefore, notAfter);
        }

        private static X509Certificate2 CreateSelfSignedSigner(
            string subject,
            int keySize,
            DateTimeOffset notBefore,
            DateTimeOffset notAfter)
        {
            using var rsa = RSA.Create(keySize);
            var request = new CertificateRequest(
                subject,
                rsa,
                Sha256,
                RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature,
                    true));
            request.CertificateExtensions.Add(
                new X509SubjectKeyIdentifierExtension(
                    request.PublicKey,
                    false));
            return request.CreateSelfSigned(notBefore, notAfter);
        }

        private static X509Certificate2 CreateIssuedCertificate(
            string subject,
            X509Certificate2 issuer,
            int keySize,
            DateTimeOffset notBefore,
            DateTimeOffset notAfter,
            string? enhancedKeyUsageOid,
            bool certificateAuthority)
        {
            using var rsa = RSA.Create(keySize);
            var request = new CertificateRequest(
                subject,
                rsa,
                Sha256,
                RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(
                    certificateAuthority,
                    false,
                    0,
                    true));
            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    certificateAuthority
                        ? X509KeyUsageFlags.KeyCertSign
                            | X509KeyUsageFlags.CrlSign
                            | X509KeyUsageFlags.DigitalSignature
                        : X509KeyUsageFlags.DigitalSignature,
                    true));
            if (enhancedKeyUsageOid is not null)
            {
                var usages = new OidCollection
                {
                    new Oid(enhancedKeyUsageOid)
                };
                request.CertificateExtensions.Add(
                    new X509EnhancedKeyUsageExtension(usages, true));
            }
            request.CertificateExtensions.Add(
                new X509SubjectKeyIdentifierExtension(
                    request.PublicKey,
                    false));
            var serial = RandomNumberGenerator.GetBytes(16);
            serial[0] &= 0x7f;
            serial[^1] |= 1;
            using var publicCertificate = request.Create(
                issuer,
                notBefore,
                notAfter,
                serial);
            return publicCertificate.CopyWithPrivateKey(rsa);
        }
    }
}
