using System.Reflection;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed record WindowsPackageVerificationServices(
    SignerPolicy Policy,
    AgentAccess.Installation.PackageVerifier Verifier);

public static class WindowsReleaseTrustProvider
{
    private const string AuthorityResource =
        "release-policy-authority.json";
    private const string PolicyEnvelopeResource =
        "production-signer-policy-envelope.json";
    private const string InitialStateResource =
        "release-trust-state.json";
    private const string RevocationResource =
        "signer-revocation.json";
    private const int MaximumDocumentBytes = 1024 * 1024;

    public static WindowsPackageVerificationServices CreatePackageServices(
        Assembly assembly,
        AgentAccess.Installation.InstallationLayout layout,
        bool allowTrustStateInitialization = false)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(layout);
        var policy = WindowsSignerPolicyProvider.LoadEmbedded(assembly);
        if (policy.Profile == SigningProfile.Development)
        {
            return new WindowsPackageVerificationServices(
                policy,
                new AgentAccess.Installation.PackageVerifier(
                    new WindowsManifestSignatureVerifier(),
                    new WindowsAuthenticodeVerifier()));
        }

        var context = LoadProductionContext(
            assembly,
            layout,
            policy,
            allowTrustStateInitialization);
        return CreateProductionServices(policy, context);
    }

    public static WindowsPackageVerificationServices
        CreatePackageServicesFromDirectory(
            string signerPolicyPath,
            AgentAccess.Installation.InstallationLayout layout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signerPolicyPath);
        ArgumentNullException.ThrowIfNull(layout);
        var policy = WindowsSignerPolicyProvider.LoadFile(signerPolicyPath);
        if (policy.Profile == SigningProfile.Development)
        {
            return new WindowsPackageVerificationServices(
                policy,
                new AgentAccess.Installation.PackageVerifier(
                    new WindowsManifestSignatureVerifier(),
                    new WindowsAuthenticodeVerifier()));
        }

        var trustRoot = Path.Combine(layout.StateRoot, "release-trust");
        var snapshot = new AgentAccess.Installation.JsonReleaseTrustStore(
            trustRoot).ReadRequired();
        var authority = snapshot.Authority;
        var envelope = snapshot.PolicyEnvelope;
        var state = snapshot.State;
        var revocation = snapshot.Revocation;
        ValidateInstallationPolicyBinding(policy, envelope.Policy);

        var context = new WindowsProductionTrustContext(
            envelope,
            authority,
            state,
            revocation);
        var policyDecision = context.EvaluatePolicy(
            AgentAccessInstallationVersion.ProductVersion);
        if (!policyDecision.Trusted)
        {
            throw Failure(policyDecision.Code);
        }
        if (revocation is not null)
        {
            var revocationDecision = AgentAccess.Installation
                .ReleasePolicyAuthenticator.VerifyRevocationSignature(
                    revocation,
                    authority);
            if (!revocationDecision.Trusted)
            {
                throw Failure(revocationDecision.Code);
            }
        }
        return CreateProductionServices(policy, context);
    }

    public static WindowsProductionTrustContext LoadProductionContext(
        Assembly assembly,
        AgentAccess.Installation.InstallationLayout layout,
        SignerPolicy installationPolicy,
        bool allowTrustStateInitialization = false)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(layout);
        InstallationValidators.ValidateSignerPolicy(installationPolicy);
        if (installationPolicy.Profile != SigningProfile.Production)
        {
            throw Failure("INSTALLATION_PRODUCTION_POLICY_REQUIRED");
        }

        var authority = LoadRequiredEmbedded<ReleasePolicyAuthority>(
            assembly,
            AuthorityResource);
        var envelope =
            LoadRequiredEmbedded<AuthenticatedProductionSignerPolicy>(
                assembly,
                PolicyEnvelopeResource);
        var embeddedState = LoadRequiredEmbedded<ReleaseTrustState>(
            assembly,
            InitialStateResource);
        ReleaseTrustValidators.ValidateReleasePolicyAuthority(authority);
        ReleaseTrustValidators
            .ValidateAuthenticatedProductionSignerPolicy(envelope);
        ReleaseTrustValidators.ValidateReleaseTrustState(embeddedState);

        var trustRoot = Path.Combine(layout.StateRoot, "release-trust");
        var store = new AgentAccess.Installation.JsonReleaseTrustStore(
            trustRoot);
        if (!store.IsEstablished)
        {
            if (!allowTrustStateInitialization)
            {
                throw Failure("RELEASE_TRUST_STATE_MISSING");
            }
            var embeddedRevocation = TryLoadEmbedded<SignerRevocationRecord>(
                assembly,
                RevocationResource);
            EnsureBootstrapStateMatches(
                embeddedState,
                envelope,
                authority,
                embeddedRevocation);
            store.Initialize(
                authority,
                envelope,
                embeddedRevocation,
                DateTimeOffset.UtcNow);
        }

        var snapshot = store.ReadRequired();
        if (!AgentAccess.Installation.JsonReleaseTrustStore.SameAuthority(
                authority,
                snapshot.Authority))
        {
            throw Failure("RELEASE_POLICY_AUTHORITY_REJECTED");
        }
        envelope = snapshot.PolicyEnvelope;
        var state = snapshot.State;
        var revocation = snapshot.Revocation;
        ValidateInstallationPolicyBinding(installationPolicy, envelope.Policy);
        if (state.ActivePolicyGeneration < embeddedState.ActivePolicyGeneration
            || state.HighestRevocationRevision
                < embeddedState.HighestRevocationRevision
            || state.ActivePolicyGeneration != envelope.Policy.Generation
            || !string.Equals(
                state.ActivePolicyId,
                envelope.Policy.PolicyId,
                StringComparison.Ordinal))
        {
            throw Failure("RELEASE_TRUST_STATE_ROLLBACK");
        }
        if (state.HighestRevocationRevision > 0
            && (revocation is null
                || revocation.Revision != state.HighestRevocationRevision))
        {
            throw Failure("RELEASE_REVOCATION_RECORD_REQUIRED");
        }

        var context = new WindowsProductionTrustContext(
            envelope,
            authority,
            state,
            revocation);
        var policyDecision = context.EvaluatePolicy(
            AgentAccessInstallationVersion.ProductVersion);
        if (!policyDecision.Trusted)
        {
            throw Failure(policyDecision.Code);
        }
        if (revocation is not null)
        {
            var revocationDecision = AgentAccess.Installation
                .ReleasePolicyAuthenticator.VerifyRevocationSignature(
                    revocation,
                    authority);
            if (!revocationDecision.Trusted)
            {
                throw Failure(revocationDecision.Code);
            }
        }
        return context;
    }

    private static void EnsureBootstrapStateMatches(
        ReleaseTrustState embeddedState,
        AuthenticatedProductionSignerPolicy envelope,
        ReleasePolicyAuthority authority,
        SignerRevocationRecord? revocation)
    {
        var expected = AgentAccess.Installation.ReleasePolicyAuthenticator
            .AcceptPolicy(
                null,
                envelope,
                authority,
                embeddedState.UpdatedAtUtc);
        if (revocation is not null)
        {
            expected = AgentAccess.Installation.ReleasePolicyAuthenticator
                .AcceptRevocation(
                    expected,
                    revocation,
                    authority,
                    embeddedState.UpdatedAtUtc);
        }
        else if (authority.MinimumRevocationRevision > 0)
        {
            throw Failure("RELEASE_REVOCATION_RECORD_REQUIRED");
        }
        if (expected.ActivePolicyGeneration
                != embeddedState.ActivePolicyGeneration
            || expected.HighestRevocationRevision
                != embeddedState.HighestRevocationRevision
            || !string.Equals(
                expected.ActivePolicyId,
                embeddedState.ActivePolicyId,
                StringComparison.Ordinal)
            || expected.AcceptedPolicyIds.Count
                != embeddedState.AcceptedPolicyIds.Count
            || expected.AcceptedPolicyIds.Any(value =>
                !embeddedState.AcceptedPolicyIds.Contains(
                    value,
                    StringComparer.Ordinal)))
        {
            throw Failure("RELEASE_TRUST_STATE_ROLLBACK");
        }
    }

    private static void ValidateInstallationPolicyBinding(
        SignerPolicy installationPolicy,
        ProductionSignerPolicy productionPolicy)
    {
        if (!string.Equals(
                installationPolicy.PolicyId,
                productionPolicy.PolicyId,
                StringComparison.Ordinal)
            || !string.Equals(
                installationPolicy.PublisherSubject,
                productionPolicy.PublisherSubject,
                StringComparison.OrdinalIgnoreCase)
            || !installationPolicy.RequireTimestamp
            || !installationPolicy.RequireOnlineRevocation
            || installationPolicy.AllowedCertificateThumbprints.Count
                != productionPolicy.AllowedCertificateThumbprints.Count
            || installationPolicy.AllowedCertificateThumbprints.Any(value =>
                !productionPolicy.AllowedCertificateThumbprints.Any(expected =>
                    string.Equals(
                        NormalizeHex(value),
                        NormalizeHex(expected),
                        StringComparison.Ordinal))))
        {
            throw Failure("INSTALLATION_PRODUCTION_POLICY_MISMATCH");
        }
    }

    private static T LoadRequiredEmbedded<T>(
        Assembly assembly,
        string resourceSuffix)
    {
        var value = TryLoadEmbedded<T>(assembly, resourceSuffix);
        return value ?? throw Failure("RELEASE_TRUST_RESOURCE_MISSING");
    }

    private static T? TryLoadEmbedded<T>(
        Assembly assembly,
        string resourceSuffix)
    {
        var matches = assembly.GetManifestResourceNames()
            .Where(name => name.EndsWith(
                resourceSuffix,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length == 0)
        {
            return default;
        }
        if (matches.Length != 1)
        {
            throw Failure("RELEASE_TRUST_RESOURCE_AMBIGUOUS");
        }
        using var stream = assembly.GetManifestResourceStream(matches[0])
            ?? throw Failure("RELEASE_TRUST_RESOURCE_MISSING");
        return DeserializeBounded<T>(stream);
    }

    private static T DeserializeBounded<T>(Stream stream)
    {
        if (!stream.CanSeek
            || stream.Length is < 1 or > MaximumDocumentBytes)
        {
            throw Failure("RELEASE_TRUST_RESOURCE_INVALID");
        }
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return InstallationJson.Deserialize<T>(bytes);
    }

    private static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

    private static WindowsPackageVerificationServices
        CreateProductionServices(
            SignerPolicy policy,
            WindowsProductionTrustContext context)
    {
        var revocationVerifier = new WindowsRevocationVerifier();
        var timestampVerifier = new WindowsTimestampVerifier(
            revocationVerifier);
        return new WindowsPackageVerificationServices(
            policy,
            new AgentAccess.Installation.PackageVerifier(
                new WindowsManifestSignatureVerifier(
                    context,
                    revocationVerifier),
                new WindowsAuthenticodeVerifier(
                    context,
                    timestampVerifier,
                    revocationVerifier)));
    }

    private static InstallationContractException Failure(string code) =>
        new(code, "The production release trust configuration failed closed.");
}
